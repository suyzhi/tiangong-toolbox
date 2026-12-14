using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using D=SolidEdgeDraft;
using F=SolidEdgeFramework;
using S=SolidEdgeFrameworkSupport;

namespace TianGongCadSuite {
    public static partial class DrawingMaker {
        static void Idle(F.Application app){ for (int k = 0; k < 6; k++) { try { app.DoIdle(); } catch { } } }

        static void ActivateDraftSheet(D.DraftDocument dft, D.Sheet sheet, F.Application app){
            try { if (dft != null) dft.Activate(); } catch { }
            try { if (sheet != null) sheet.Activate(); } catch { }
            try {
                if (dft != null) {
                    dft.DisplayRelationshipHandles = false;
                    dft.DisplayAlignmentIndicator = false;
                }
            } catch { }
            if (app != null) Idle(app);
        }

        public static DrawingOutcome Part(F.Application app, string modelPath, DrawingOptions opt){
            var o = new DrawingOutcome { Model = modelPath };
            if (opt == null) opt = new DrawingOptions();
            D.DraftDocument dft = null;
            F.SolidEdgeDocument prevActiveDoc = null;
            bool oldAlerts = true, alertsChanged = false;
            try {
                try { prevActiveDoc = app.ActiveDocument as F.SolidEdgeDocument; } catch { }
                try { oldAlerts = app.DisplayAlerts; app.DisplayAlerts = false; alertsChanged = true; } catch { }
                // 覆盖保存前先检查目标 .dft 是否已在天工打开，避免耗时出完图后在 SaveAs 最后一步失败丢图
                if (opt.Save && opt.Overwrite) CheckTargetNotOpen(app, ResolveTargetPath(modelPath, opt));
                // 模板解析：
                //   1) 用户通过「替换模板」显式指定 TemplatePath → 统一用该模板并按其实际纸张图幅排版；
                //   2) 外部测试显式传入 TemplateA4/TemplateA3 → 保留双模板按图幅择优兼容；
                //   3) 默认 → 统一使用 A4-SK图纸+.dft（DrawingTemplates.FindDefault）。
                string singleTpl = "";
                string a4 = "", a3 = "";
                if (!string.IsNullOrEmpty(opt.TemplatePath)) {
                    singleTpl = opt.TemplatePath.Trim();
                    if (!File.Exists(singleTpl)) throw new InvalidOperationException("找不到指定的工程图模板：" + singleTpl);
                } else if (!string.IsNullOrEmpty(opt.TemplateA4) || !string.IsNullOrEmpty(opt.TemplateA3)) {
                    a4 = !string.IsNullOrEmpty(opt.TemplateA4) ? opt.TemplateA4 : DrawingTemplates.FindCompany(app, "A4");
                    a3 = !string.IsNullOrEmpty(opt.TemplateA3) ? opt.TemplateA3 : DrawingTemplates.FindCompany(app, "A3");
                    if (a3.Length == 0 && a4.Length == 0) a3 = DrawingTemplates.FindFallback(app);
                    if (a3.Length == 0 && a4.Length == 0) throw new InvalidOperationException("找不到工程图模板（天工安装目录 Template\\SK先惠）。");
                } else {
                    singleTpl = DrawingTemplates.FindDefault(app);
                    if (singleTpl.Length == 0) throw new InvalidOperationException("找不到默认工程图模板（" + DrawingTemplates.DefaultFileName + "）。");
                }
                // 0. 在建立 ModelLink 前同步模型属性别名、补齐模板引用空键并计算材质与物理质量，从根源消除标题栏「错误: 没有参考」
                var preSnap = PrepareModelPropertiesBeforeLink(app, modelPath);
                // 1. 先用可用模板建一张，借它的模型链接读零件（不用在 CAD 里另开窗口）
                string openedTpl = singleTpl.Length > 0 ? singleTpl : (a4.Length > 0 ? a4 : a3);
                dft = (D.DraftDocument)app.Documents.Add("SolidEdge.DraftDocument", openedTpl);
                ActivateDraftSheet(dft, dft.ActiveSheet, app);
                var link = dft.ModelLinks.Add(modelPath);
                object model = link.ModelDocument;
                if (model == null) throw new InvalidOperationException("无法读取三维模型文档（文件可能已损坏、丢失或加密不可读）。");
                double x0, y0, z0, x1, y1, z1; link.Range3d(out x0, out y0, out z0, out x1, out y1, out z1);
                var range = new[] { x0, y0, z0, x1, y1, z1 };
                var facts = DrawingModelRead.Facts(model, range);
                double maxSize = Math.Max(facts.Size[0], Math.Max(facts.Size[1], facts.Size[2]));
                if (!DrawingModelRead.HasGeometry(model) || double.IsNaN(maxSize) || double.IsInfinity(maxSize) || maxSize < 1e-5)
                    throw new InvalidOperationException("三维模型没有有效设计实体（空模型、仅含草图/曲面或实体被抑制），无法出图。");
                var holes = DrawingModelRead.Holes(model);
                DrawingLayout.Mouths(facts, holes, range);
                int oblique = holes.Count(h => Math.Abs(h.Axis.X) < 0.9998 && Math.Abs(h.Axis.Y) < 0.9998 && Math.Abs(h.Axis.Z) < 0.9998);
                if (oblique > 0) o.Notes.Add("有 " + oblique + " 个斜孔（轴线不沿 X/Y/Z），位置没标，请人工补");
                string kindTag = DrawingStandardsRules.ProcessCategoryLabel(facts.ProcessCategory);
                o.Notes.Add("视图 模型[" + kindTag + "]：孔 X/Y/Z=" + string.Join("/", facts.Holes) + " 台阶=" + string.Join("/", facts.Steps) + " 倒角=" + facts.Chamfers.Count + "(最大 C" + facts.ChamferMax + ") 三维孔=" + holes.Count);
                // 2. 选视图、排版：单模板模式（默认 A4-SK图纸+.dft 或用户替换模板）直接按模板真实图幅排版，零重复开关文档
                var specs = DrawingLayout.Choose(facts);
                double iw, ih; DrawingLayout.IsoBox(facts.Size, out iw, out ih);
                DwgLayout lay;
                if (singleTpl.Length > 0) {
                    lay = DrawingLayout.ArrangeForSheet(specs, ReadSheetZones(dft.ActiveSheet, SheetZones.A4()), iw, ih);
                } else {
                    if (a4.Length > 0 && a3.Length > 0) lay = DrawingLayout.Arrange(specs, iw, ih);
                    else if (a3.Length > 0) lay = DrawingLayout.ArrangeForSheet(specs, SheetZones.A3(), iw, ih);
                    else lay = DrawingLayout.ArrangeForSheet(specs, SheetZones.A4(), iw, ih);
                    string wantTpl = lay.Zones.Name == "A4" ? a4 : a3;
                    if (!string.Equals(openedTpl, wantTpl, StringComparison.OrdinalIgnoreCase)) {
                        try { dft.Close(false); } catch { }
                        dft = null;
                        dft = (D.DraftDocument)app.Documents.Add("SolidEdge.DraftDocument", wantTpl);
                        ActivateDraftSheet(dft, dft.ActiveSheet, app);
                        link = dft.ModelLinks.Add(modelPath);
                    }
                }
                o.Sheet = lay.Zones.Name; o.Scale = DrawingPlan.ScaleText(lay.Scale);
                // 切换为公司标准尺寸样式（A4-国标-水平 / A4-国标 / A3-国标-水平 / A3-国标）：模板保存时常停留在 A4-孔 / A4-水平2 / A3-孔，
                // 必须同时锁定文档活动样式 + 标注集合 Style + 逐对象兜底核验，确保所有尺寸、孔标注、倒角、形位公差、粗糙度均不落回默认样式；
                // 若模板缺公司样式，提前记录原活动样式以便检索中心线后无损恢复，防止活动样式残留为「中心线」。
                string origActiveStyle = DwgWriter.GetActiveStyle(dft);
                var stylesAvail = DwgWriter.AvailableStyles(dft);
                string dimStyle = DrawingStyleRules.PrimaryDimensionStyle(stylesAvail, lay.Zones.Name, opt.DimensionStyle);
                string engraveStyle = DrawingStyleRules.EngravingStyle(stylesAvail, lay.Zones.Name);
                string centerStyle = DrawingStyleRules.CenterMarkStyle(stylesAvail, lay.Zones.Name);
                string restoreStyle = dimStyle.Length > 0 ? dimStyle : origActiveStyle;
                o.Style = dimStyle;
                if (dimStyle.Length == 0) o.Notes.Add("模板未找到所选国标尺寸样式，已沿用模板原样式");
                D.Sheet sheet = dft.ActiveSheet;
                DwgWriter.ApplySheetStyle(dft, sheet, dimStyle);
                // 标题栏的「比例」读的是图纸比例
                try { if (lay.Scale >= 1) sheet.SheetSetup.SetScale(lay.Scale, 1); else sheet.SheetSetup.SetScale(1, Math.Round(1 / lay.Scale, 3)); } catch (Exception e) { o.Notes.Add("图纸比例没设上：" + e.Message); }
                // 3. 视图
                var views = new Dictionary<DwgViewRole, D.DrawingView>();
                var mainSpec = lay.Get(DwgViewRole.Main);
                var main = sheet.DrawingViews.AddPartView(link, D.ViewOrientationConstants.igTopView, lay.Scale, mainSpec.X, mainSpec.Y, D.PartDrawingViewTypeConstants.sePartDesignedView);
                var dMain = Unit(mainSpec.Axis, mainSpec.Sign); var xMain = Unit(mainSpec.Horizontal, mainSpec.HorzSign);
                main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
                SetViewScaleText(main, lay.Scale);
                // 改朝向后必须 Update：不然视图里的图元还是原来俯视的样子，折叠出的投影却按新朝向（探针 4，015 主视图"转了 90°"就是这个）
                try { main.Update(); } catch { }
                Idle(app);
                // 自动可见性自检（实测 1.5kw电机法兰-1 与 SK26.01-W1197 传动轴01）：
                //   · 机加件/板件：若当前主视图把另一侧法兰上的孔遮挡，试翻反面比较可见圆数；仅当翻转后仍有真实三维孔被遮挡时才补第 2 页背面视图（不因外凸台圆 Ø110 误补空白页）；
                //   · 车床回转件：若键槽/径向孔圆弧被遮挡在背面（HiddenArcCount + HiddenCircleCount > 0），仅翻转视线 dMain（保持水平朝向 xMain 不变，确保右端左视图仍正对端面孔）。
                if (facts.PartKind == DrawingPartKind.Lathe) {
                    int hidL0 = DrawingViewRead.HiddenCircleCount(main) + DrawingViewRead.HiddenArcCount(main);
                    if (hidL0 > 0) {
                        var eL0 = DrawingViewRead.Edges(main);
                        int visL0 = eL0.Count(ed => ed.Kind == DwgKind.Circle || ed.Kind == DwgKind.Arc);
                        try {
                            main.SetViewOrientation(-dMain.X, -dMain.Y, -dMain.Z, xMain.X, xMain.Y, xMain.Z);
                            main.Update(); Idle(app);
                            int hidL1 = DrawingViewRead.HiddenCircleCount(main) + DrawingViewRead.HiddenArcCount(main);
                            int visL1 = DrawingViewRead.Edges(main).Count(ed => ed.Kind == DwgKind.Circle || ed.Kind == DwgKind.Arc);
                            if (visL1 > visL0 || (visL1 == visL0 && hidL1 < hidL0)) {
                                mainSpec.Sign = -mainSpec.Sign;
                                dMain = Unit(mainSpec.Axis, mainSpec.Sign);
                                o.Notes.Add("视图 车床主视图已自动翻转至键槽/径向特征可见一侧（可见弧圆 " + visL0 + " → " + visL1 + "）");
                            } else {
                                main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
                                main.Update(); Idle(app);
                            }
                        } catch {
                            try { main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z); main.Update(); Idle(app); } catch { }
                        }
                    }
                } else if (facts.PartKind != DrawingPartKind.ProfileFrame) {
                    int hid0 = DrawingViewRead.HiddenCircleCount(main);
                    if (hid0 > 0) {
                        int vis0 = DrawingViewRead.Edges(main).Count(ed => ed.Kind == DwgKind.Circle);
                        bool keepHorzSign = facts.BlindPlus[mainSpec.Horizontal] != facts.BlindMinus[mainSpec.Horizontal];
                        double tryUx = keepHorzSign ? xMain.X : -xMain.X;
                        double tryUy = keepHorzSign ? xMain.Y : -xMain.Y;
                        double tryUz = keepHorzSign ? xMain.Z : -xMain.Z;
                        try {
                            main.SetViewOrientation(-dMain.X, -dMain.Y, -dMain.Z, tryUx, tryUy, tryUz);
                            main.Update(); Idle(app);
                            int hid1 = DrawingViewRead.HiddenCircleCount(main);
                            int vis1 = DrawingViewRead.Edges(main).Count(ed => ed.Kind == DwgKind.Circle);
                            if (vis1 > vis0 || (vis1 == vis0 && hid1 < hid0)) {
                                mainSpec.Sign = -mainSpec.Sign;
                                if (!keepHorzSign) mainSpec.HorzSign = -mainSpec.HorzSign;
                                dMain = Unit(mainSpec.Axis, mainSpec.Sign);
                                xMain = Unit(mainSpec.Horizontal, mainSpec.HorzSign);
                                o.Notes.Add("视图 主视图已自动翻转至孔口完全可见一侧（可见圆 " + vis0 + " → " + vis1 + "）");
                            } else {
                                main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
                                main.Update(); Idle(app);
                            }
                        } catch {
                            try { main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z); main.Update(); Idle(app); } catch { }
                        }
                        // 仅当仍有真实三维孔（非实体外凸台圆）被遮挡在背面时，才补第 2 页背面视图
                        int occThrough;
                        int occAny = CountOccludedModelHoles(main, holes, range, out occThrough);
                        if (occAny > 0 && lay.Get(DwgViewRole.Back) == null && !lay.Dropped.Contains(DwgViewRole.Back)) {
                            lay.Dropped.Add(DwgViewRole.Back);
                        }
                    }
                }
                if (DrawingViewRead.Edges(main).Count == 0)
                    throw new InvalidOperationException("主视图未投影出任何有效模型边线（空模型或不可见实体），已中止保存。");
                Center(main, mainSpec.X, mainSpec.Y, true, true);
                views[DwgViewRole.Main] = main;
                // 全局字母防重名分配器：存在剖视 A-A 时先占去 A，使基准自动顺延为 B、向视图顺延为 C，杜绝剖面/基准/向视图字母碰撞
                var letters = new DrawingLetterAllocator();
                var below = lay.Get(DwgViewRole.Below);
                if (below != null && below.Section) {
                    var sec = Section(main, holes, range, facts, app);
                    if (sec != null) {
                        letters.Reserve("A");
                        SetViewScaleText(sec, lay.Scale); Center(sec, below.X, below.Y, true, true); views[DwgViewRole.Below] = sec;
                        o.Notes.Add("视图 加了剖视 A-A（" + (facts.PartKind == DrawingPartKind.Lathe ? "回转内孔" : "台阶孔") + "）");
                    } else below.Section = false;
                }
                string primaryDatum = letters.AllocateDatum();
                var revInfo = DrawingStandardsRules.DetectRevision(Path.GetFileNameWithoutExtension(modelPath));
                if (below != null && !below.Section) {
                    try { var v = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldDown, below.X, below.Y); Idle(app); SetViewScaleText(v, lay.Scale); Center(v, below.X, below.Y, false, true); views[DwgViewRole.Below] = v; }
                    catch (Exception e) { o.Notes.Add("俯视图建不出来：" + e.Message); }
                }
                var right = lay.Get(DwgViewRole.Right);
                if (right != null) {
                    try {
                        var v = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldRight, right.X, right.Y);
                        Idle(app); SetViewScaleText(v, lay.Scale); Center(v, right.X, right.Y, true, false);
                        // 车床端面图可见性自检：若左视图正对的是无孔盲端（孔被遮挡在另一头，HiddenCircleCount > 0），
                        // 翻转主视图水平朝向（保持主视线不变）并重折左视图，确保端面孔 100% 可见、绝不出现虚空孔标注。
                        if (facts.PartKind == DrawingPartKind.Lathe && DrawingViewRead.HiddenCircleCount(v) > 0) {
                            try {
                                v.Delete();
                                mainSpec.HorzSign = -mainSpec.HorzSign;
                                xMain = Unit(mainSpec.Horizontal, mainSpec.HorzSign);
                                main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
                                main.Update(); Idle(app); Center(main, mainSpec.X, mainSpec.Y, true, true);
                                v = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldRight, right.X, right.Y);
                                Idle(app); SetViewScaleText(v, lay.Scale); Center(v, right.X, right.Y, true, false);
                                o.Notes.Add("视图 车床主视图已自动左右翻转，使端面盲孔正对左视图完全可见");
                            } catch { }
                        }
                        views[DwgViewRole.Right] = v;
                    } catch (Exception e) { o.Notes.Add("左视图建不出来：" + e.Message); }
                }
                // Wave 2：细长件先准备断裂比例（暂不插断口线），待 Phase 1 坐标/主尺寸建完后再插入 BreakLinePairs 精确收拢
                var pendingBreak = PrepareBreakViewScale(dft, sheet, views, lay, facts, opt, app, o);
                // 左视图 / 主视图看不到的那面有盲孔口：补右视图 / 后视图（DrawingLayout.Facing；补了比例会缩小就不补，提示人工）；底面的只提示
                foreach (var dr in lay.Dropped) o.Notes.Add("视图 " + (dr == DwgViewRole.Left ? "右端面" : "背面") + "有盲孔，补视图图纸放不下（比例要缩小），没补，这些孔请人工补标");
                if (facts.BottomBlind > 0 && (below == null || !below.Section)) o.Notes.Add("视图 底面有 " + facts.BottomBlind + " 个盲孔，俯视图里看不到，请人工补仰视图或局部视图标注");
                var leftV = lay.Get(DwgViewRole.Left);
                if (leftV != null) {
                    try { var v = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldLeft, leftV.X, leftV.Y); Idle(app); SetViewScaleText(v, lay.Scale); Center(v, leftV.X, leftV.Y, true, false); views[DwgViewRole.Left] = v; o.Notes.Add("视图 右端面有盲孔：加了右视图"); }
                    catch (Exception e) { o.Notes.Add("右视图建不出来：" + e.Message); }
                }
                var back = lay.Get(DwgViewRole.Back);
                if (back != null) {
                    try {
                        // 后视图：视线反过来、屏幕 x 也反过来（上方不变）
                        var v = sheet.DrawingViews.AddPartView(link, D.ViewOrientationConstants.igTopView, lay.Scale, back.X, back.Y, D.PartDrawingViewTypeConstants.sePartDesignedView);
                        v.SetViewOrientation(-dMain.X, -dMain.Y, -dMain.Z, -xMain.X, -xMain.Y, -xMain.Z);
                        SetViewScaleText(v, lay.Scale);
                        try { v.Update(); } catch { }
                        Idle(app); Center(v, back.X, back.Y, true, true); views[DwgViewRole.Back] = v; o.Notes.Add("视图 背面有盲孔：加了后视图");
                    } catch (Exception e) { o.Notes.Add("后视图建不出来：" + e.Message); }
                }
                var isoSpec = lay.Get(DwgViewRole.Iso);
                D.DrawingView iso = null;
                if (isoSpec != null) {
                    try {
                        // 轴测图一律 Z 朝上（板子平躺），四个上方轴测里优先正对主视图面，并使零件主长边/45°主斜边在轴测屏上呈横向舒展（避免角垫片竖立成二维叉子）
                        iso = sheet.DrawingViews.AddPartView(link, IsoOrientation(dMain, xMain, main), lay.IsoScale, isoSpec.X, isoSpec.Y, D.PartDrawingViewTypeConstants.sePartDesignedView);
                        SetViewScaleText(iso, lay.IsoScale);
                        try { iso.Defaults_ShowTangentEdges = false; } catch { }
                        Idle(app); Center(iso, isoSpec.X, isoSpec.Y, true, true);
                        views[DwgViewRole.Iso] = iso;
                    } catch (Exception e) { o.Notes.Add("轴测图建不出来：" + e.Message); }
                }
                o.Views = views.Count;
                // 4. 尺寸
                var w = new DwgWriter(sheet, dft, dimStyle);
                w.Space = new DwgSpace(lay.Zones);
                // 轴测图先登记带 4mm 缓冲的障碍框，确保引线标注和位置度框绝不撞上轴测图；
                // 正投影视图由 Annotate 按真实轮廓框（而非带十余毫米留白的 SheetBox）精准登记，使引线紧凑贴近零件。
                if (iso != null) {
                    var ib = IsoContourSheetBox(iso);
                    w.Space.AddView(new[] { ib[0] - 0.003, ib[1] - 0.003, ib[2] + 0.003, ib[3] + 0.003 });
                }
                var datum3D = ModelDatum3D.Compute(range, facts, holes, mainSpec);
                Wave2Carry wave2;
                bool hasPrecisionFit, hasMachinedDatumOnWeld;
                Annotate(dft, sheet, w, views, lay, holes, range, facts, datum3D, opt, centerStyle, pendingBreak, letters, primaryDatum, app, o, out wave2, out hasPrecisionFit, out hasMachinedDatumOnWeld);
                foreach (var kv in views) o.Notes.Add("视图 " + kv.Key + " " + Describe(kv.Value));
                // 检索圆孔十字中心标记与圆柱中心线：遵循绘图规范，型材框架与无攻丝单根型材端面屏蔽自动中心线
                if (!DrawingStandardsRules.ShouldSuppressAutoCenterMarks(facts.ProcessCategory, false)) {
                    if (centerStyle.Length > 0) DwgWriter.SetActiveStyle(dft, centerStyle);
                    try {
                        if (!ShouldSkipViewCenters(main, facts, holes)) RetrieveCenters(main, centerStyle);
                        foreach (var kv in views) {
                            if (kv.Key != DwgViewRole.Main && kv.Key != DwgViewRole.Iso && !ShouldSkipViewCenters(kv.Value, facts, holes))
                                RetrieveCenters(kv.Value, centerStyle);
                        }
                    } finally {
                        if (dimStyle.Length > 0) DwgWriter.ApplySheetStyle(dft, sheet, dimStyle);
                        else if (restoreStyle.Length > 0) DwgWriter.SetActiveStyle(dft, restoreStyle);
                    }
                }
                // 5.1 Wave 4：厚钣金折弯醒目标注「禁止刨槽折弯」 + 焊接件标准焊高对照表（先于刻字落位，大块图注优先占位，刻字再绕开挑紧凑钝角空位）
                if (opt.AutoTechRequirements && DrawingStandardsRules.ShouldPlaceNoVGrooveBendNote(facts)) {
                    PlaceFrameMaterialSpecNote(sheet, lay.Zones, w.Space, "禁止刨槽折弯", o);
                }
                bool weldTablePlaced = PlaceWeldHeightTable(dft, sheet, w, lay.Zones, facts, opt, o);
                bool needWeldTableOnSheet2 = facts.ProcessCategory == DrawingProcessCategory.Weldment && opt.AutoTechRequirements && !weldTablePlaced;
                // 5.2 刻字：在轴测图外轮廓就近挑紧凑钝角位置（cosθ <= -0.34）挂刻字引线并删掉模板旧引线；无轴测图时清理悬空刻字球标并省略刻字字体条款
                ActivateDraftSheet(dft, sheet, app);
                bool hasEngraving = false;
                if (iso != null) {
                    hasEngraving = Engrave(dft, sheet, iso, lay.Zones, w.Space, Path.GetFileNameWithoutExtension(modelPath), engraveStyle, restoreStyle, dimStyle.Length > 0, o);
                } else {
                    RemoveUnboundEngravingBalloons(sheet);
                    if (restoreStyle.Length > 0) DwgWriter.SetActiveStyle(dft, restoreStyle);
                }
                ApplyTechRequirements(dft, sheet, lay.Zones, facts, modelPath, revInfo, hasPrecisionFit, hasMachinedDatumOnWeld, opt, o, false, hasEngraving);
                DwgWriter.ClearCollectionStyles(sheet);
                o.Dimensions = w.Created; o.Failed = w.Failed; o.Notes.AddRange(w.Notes);
                // 5.5 Wave 2：补画底面/背面/右端面盲孔视图、斜孔向视图、局部放大详图与多孔表（第 1 页空位优先，放不下自动建第 2 页）
                BuildSheet2AndDetails(dft, sheet, link, w, views, lay, holes, range, facts, datum3D, opt, wave2, letters, needWeldTableOnSheet2, dimStyle, centerStyle, restoreStyle, app, o);
                ActivateDraftSheet(dft, sheet, app);
                try { dft.UpdatePropertyTextCacheAndDisplay(); } catch { try { dft.UpdatePropertyTextDisplay(); } catch { } }
                // 6. 存（含可选同目录 PDF 与钣金 1:1 展开 DXF）；存盘后属性引线全部解析完成，再执行 Wave 4 工艺与交付门禁自查
                if (opt.Save) o.Output = SaveAs(app, dft, modelPath, opt, o);
                Idle(app);
                RunStandardsPreflightAudit(dft, sheet, facts, holes, modelPath, revInfo, hasPrecisionFit, opt, o, false, preSnap);
                TryExportSheetMetalDxf(model, !string.IsNullOrEmpty(o.Output) ? o.Output : ResolveTargetPath(modelPath, opt), opt, o);
                o.Ok = true;
            } catch (Exception e) {
                o.Notes.Add("出图失败：" + e.Message);
                Log.Write("DrawingMaker", e);
            } finally {
                bool closedDft = false;
                if (dft != null && (opt.Close || !o.Ok)) { try { dft.Close(false); closedDft = true; } catch { } }
                if (closedDft && prevActiveDoc != null && !ReferenceEquals(prevActiveDoc, dft)) { try { prevActiveDoc.Activate(); } catch { } }
                if (alertsChanged) { try { app.DisplayAlerts = oldAlerts; } catch { } }
            }
            return o;
        }

        static void RemoveUnboundEngravingBalloons(D.Sheet sheet){
            if (sheet == null) return;
            try {
                var bs = (S.Balloons)sheet.Balloons;
                for (int i = bs.Count; i >= 1; i--) {
                    string t = "";
                    try { t = bs.Item(i).BalloonText ?? ""; } catch { }
                    if (t.Contains("刻字")) bs.Item(i).Delete();
                }
            } catch { }
        }

        static SheetZones ReadSheetZones(D.Sheet sheet, SheetZones fallback){
            if (sheet != null) {
                try {
                    double sw = sheet.SheetSetup.SheetWidth;
                    double sh = sheet.SheetSetup.SheetHeight;
                    if (sw > 0.10 && sh > 0.10) return SheetZones.ForSheetSize(sw, sh);
                } catch { }
            }
            return fallback ?? SheetZones.A4();
        }

        // ---- 装配图 ----
        // 公司装配图（普查 SK26.01-OK010-05-07A 等）：两个正投影标外形尺寸 + 一个轴测图挂零件序号 + 明细表（公司配置 SK-BOM）。
        // 按模板实际图幅（默认 A4-SK图纸+.dft，替换模板时自动适配 A3/A4）排布主/俯视图、轴测图与明细表。
        public static DrawingOutcome Assembly(F.Application app, string asmPath, DrawingOptions opt){
            var o = new DrawingOutcome { Model = asmPath };
            if (opt == null) opt = new DrawingOptions();
            D.DraftDocument dft = null;
            F.SolidEdgeDocument prevActiveDoc = null;
            bool oldAlerts = true, alertsChanged = false;
            try {
                try { prevActiveDoc = app.ActiveDocument as F.SolidEdgeDocument; } catch { }
                try { oldAlerts = app.DisplayAlerts; app.DisplayAlerts = false; alertsChanged = true; } catch { }
                if (opt.Save && opt.Overwrite) CheckTargetNotOpen(app, ResolveTargetPath(asmPath, opt));
                string tpl = "";
                if (!string.IsNullOrEmpty(opt.TemplatePath)) {
                    tpl = opt.TemplatePath.Trim();
                    if (!File.Exists(tpl)) throw new InvalidOperationException("找不到指定的工程图模板：" + tpl);
                } else if (!string.IsNullOrEmpty(opt.TemplateA3)) {
                    tpl = opt.TemplateA3;
                } else {
                    tpl = DrawingTemplates.FindDefault(app);
                }
                if (tpl.Length == 0) throw new InvalidOperationException("找不到默认工程图模板（" + DrawingTemplates.DefaultFileName + "）。");
                var asmPreSnap = PrepareModelPropertiesBeforeLink(app, asmPath);
                dft = (D.DraftDocument)app.Documents.Add("SolidEdge.DraftDocument", tpl);
                ActivateDraftSheet(dft, dft.ActiveSheet, app);
                D.Sheet sheet = dft.ActiveSheet;
                var z = ReadSheetZones(sheet, SheetZones.A4());
                // 装配图同样切到所选国标尺寸样式（A4-国标-水平 / A4-国标 / A3-国标-水平 / A3-国标），避免继承 A4-孔 / A3-孔 变成单边箭头
                string origActiveStyle = DwgWriter.GetActiveStyle(dft);
                string dimStyle = DrawingStyleRules.PrimaryDimensionStyle(DwgWriter.AvailableStyles(dft), z.Name, opt.DimensionStyle);
                string restoreStyle = dimStyle.Length > 0 ? dimStyle : origActiveStyle;
                o.Style = dimStyle;
                if (dimStyle.Length == 0) o.Notes.Add("模板未找到所选国标尺寸样式，已沿用模板原样式");
                DwgWriter.ApplySheetStyle(dft, sheet, dimStyle);
                var link = dft.ModelLinks.Add(asmPath);
                var af = DrawingModelRead.ReadAssemblyFrameFacts(link.ModelDocument, asmPath);
                var asmRole = DrawingStandardsRules.ClassifyAssemblyRole(af);
                SyncModelPropertiesForTitleBlock(app, dft, link.ModelDocument, asmPath, asmRole, af);
                BindAssemblyMaterialInTitleBlock(dft, sheet, link.ModelDocument);
                if (asmRole == AssemblyDrawingRole.AluminumProfileFrame || asmRole == AssemblyDrawingRole.WeldmentFrame) {
                    BuildAssemblyFrameDrawing(app, dft, sheet, link, asmPath, af, asmRole, z, origActiveStyle, dimStyle, restoreStyle, opt, o, asmPreSnap);
                    return o;
                }
                // 装配的 ModelLink.Range3d 天工给的是一个假的 200×200×200（e2e asm-3 实测），外形尺寸要从视图量：
                // 先按 1:10 放主视图 + 俯视图，读它们在图纸上多大，换算出真实的长宽高，再定比例、挪位置
                const double s0 = 0.1;
                var main = sheet.DrawingViews.AddAssemblyView(link, D.ViewOrientationConstants.igFrontView, s0, z.Main[0] + z.MainW * 0.35, z.Main[1] + z.MainH * 0.70, D.AssemblyDrawingViewTypeConstants.seAssemblyDesignedView);
                Idle(app);
                var mainEdges0 = DrawingViewRead.Edges(main);
                if (mainEdges0.Count == 0)
                    throw new InvalidOperationException("装配主视图未投影出任何有效边线（装配为空或子零件全部缺失/未加载），已中止保存。");
                D.DrawingView below = null;
                try { below = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldDown, z.Main[0] + z.MainW * 0.35, z.Main[1] + z.MainH * 0.25); Idle(app); } catch (Exception e) { o.Notes.Add("俯视图建不出来：" + e.Message); }
                // 视图的 Range 四周带一圈固定留白（1:10 时把 188 宽量成 326），所以量视图里图元的外框（视图坐标 = 模型尺寸）
                var mb0 = DrawingPlan.Box(mainEdges0);
                double sx = mb0[2] - mb0[0], sz = mb0[3] - mb0[1], sy = 0;
                if (below != null) {
                    var belowEdges0 = DrawingViewRead.Edges(below);
                    if (belowEdges0.Count > 0) { var bb0 = DrawingPlan.Box(belowEdges0); sy = bb0[3] - bb0[1]; }
                }
                if (sx < 1e-4 || sz < 1e-4) { var r0 = DwgWriter.SheetBox(main); sx = (r0[2] - r0[0]) / s0; sz = (r0[3] - r0[1]) / s0; }
                if (sx < 1e-4 || sz < 1e-4)
                    throw new InvalidOperationException("无法测量装配体有效外形尺寸（模型可能为空），已中止保存。");
                if (sy < 1e-4) {
                    if (below != null) { try { var br0 = DwgWriter.SheetBox(below); sy = (br0[3] - br0[1]) / s0; } catch { } }
                    if (sy < 1e-4) sy = sx * 0.5;
                }
                // 主视图 X×Z，俯视图 X×Y 在下面；左边主区放两个正投影
                double mainSpanW = Math.Max(0.080, z.MainW * 0.88);
                double availW = mainSpanW - 2 * DrawingLayout.DimBand, availH = z.MainH - 3 * DrawingLayout.DimBand - DrawingLayout.Gap;
                double scale = DrawingPlan.PickScale(sx, sz + sy, availW, availH);
                o.Sheet = z.Name; o.Scale = DrawingPlan.ScaleText(scale);
                try { if (scale >= 1) sheet.SheetSetup.SetScale(scale, 1); else sheet.SheetSetup.SetScale(1, Math.Round(1 / scale, 3)); } catch { }
                try { main.ScaleFactor = scale; SetViewScaleText(main, scale); Idle(app); } catch (Exception e) { Log.Write("DrawingAsmScale", e); }
                if (below != null) { try { if (Math.Abs(below.ScaleFactor - scale) > 1e-9) below.ScaleFactor = scale; SetViewScaleText(below, scale); Idle(app); } catch { } }
                double left = z.Main[0] + DrawingLayout.DimBand + 0.004, top = z.Main[3] - DrawingLayout.DimBand + 0.002;
                double orthoGapY = DrawingLayout.Gap * 0.72;
                double mx = left + sx * scale / 2, my = top - sz * scale / 2;
                Center(main, mx, my, true, true);
                // 折叠出来的俯视图只沿 Y 移动，保持与主视图水平投影对齐
                if (below != null) { double by = my - sz * scale / 2 - orthoGapY - sy * scale / 2; Center(below, mx, by, false, true); }
                // 轴测图 + 明细表
                double isoX0 = z.Iso[0], isoX1 = z.Iso[2], isoY0 = z.Iso[1], isoY1 = z.Iso[3];
                double iw, ih; DrawingLayout.IsoBox(new[] { sx, sy, sz }, out iw, out ih);
                double isoScale = Math.Min(scale, DrawingPlan.PickScale(iw, ih, Math.Max(0.02, isoX1 - isoX0 - 0.014), Math.Max(0.02, isoY1 - isoY0 - 0.014)));
                var iso = sheet.DrawingViews.AddAssemblyView(link, D.ViewOrientationConstants.igTopFrontRightView, isoScale, (isoX0 + isoX1) / 2, (isoY0 + isoY1) / 2, D.AssemblyDrawingViewTypeConstants.seAssemblyDesignedView);
                SetViewScaleText(iso, isoScale);
                Idle(app); Center(iso, (isoX0 + isoX1) / 2, (isoY0 + isoY1) / 2, true, true);
                o.Views = below == null ? 2 : 3;
                var w = new DwgWriter(sheet, dft, dimStyle);
                w.Space = new DwgSpace(z);
                // 明细表 + 序号：先以 AutoBalloon=0 生成试探明细表量取精确占高，核查主/俯正投影是否与明细表碰撞并按需缩窄左移，
                // 待正投影与轴测图全部定格在最终安全位后，再统一标注外形总长宽高并重建带件号球标的明细表，杜绝视图压明细表与球标闯公差表。
                try {
                    var probePl = dft.PartsLists.Add(iso, "SK-BOM", 0, 1);
                    Idle(app);
                    try { probePl.SetOrigin(z.Width - 0.005, 0.0445); } catch (Exception e) { Log.Write("DrawingBomOrigin", e); }
                    int rows = 0; try { rows = probePl.Rows.Count; } catch { }
                    double bx0, by1;
                    MeasurePartsListBounds(probePl, z, rows, out bx0, out by1);
                    double orthoRight = MeasureOrthoRight(main, below, z);
                    bool orthoHitsBom = CheckOrthoHitsBom(main, below, bx0, by1);
                    double ix = (isoX0 + isoX1) / 2, iy = (isoY0 + isoY1) / 2, s2 = isoScale;
                    bool placed = !orthoHitsBom && DrawingLayout.PlaceAssemblyIso(z, orthoRight, bx0, by1, iw, ih, scale, out ix, out iy, out s2);
                    if ((!placed || orthoHitsBom) && bx0 > z.Main[0] + 0.085) {
                        // 明细表较宽导致俯视图右侧撞入明细表（如 180mm 宽 SK-BOM），或长明细表挤满右区：
                        // 将正投影可用宽度收窄到明细表左边界以左，确保主/俯视图完整落于左侧净空，同时把轴测图放到明细表正上方或左侧空区。
                        double rightClear = orthoHitsBom ? (bx0 - 0.006) : (bx0 - 0.065);
                        double narrowAvailW = Math.Max(0.052, rightClear - z.Main[0] - 1.4 * DrawingLayout.DimBand);
                        double newScale = DrawingPlan.PickScale(sx, sz + sy, narrowAvailW, availH);
                        if (newScale < scale - 1e-9) {
                            scale = newScale;
                            o.Scale = DrawingPlan.ScaleText(scale);
                            try { if (scale >= 1) sheet.SheetSetup.SetScale(scale, 1); else sheet.SheetSetup.SetScale(1, Math.Round(1 / scale, 3)); } catch { }
                            try { main.ScaleFactor = scale; SetViewScaleText(main, scale); Idle(app); } catch { }
                            if (below != null) { try { if (Math.Abs(below.ScaleFactor - scale) > 1e-9) below.ScaleFactor = scale; SetViewScaleText(below, scale); Idle(app); } catch { } }
                            mx = left + sx * scale / 2; my = top - sz * scale / 2;
                            Center(main, mx, my, true, true);
                            if (below != null) { double by = my - sz * scale / 2 - orthoGapY - sy * scale / 2; Center(below, mx, by, false, true); }
                            orthoRight = MeasureOrthoRight(main, below, z);
                        }
                        placed = DrawingLayout.PlaceAssemblyIso(z, orthoRight, bx0, by1, iw, ih, scale, out ix, out iy, out s2);
                    }
                    if (!placed) {
                        double fx0 = Math.Min(orthoRight, Math.Max(z.Main[0] + 0.015, bx0 - 0.060));
                        double fx1 = Math.Max(fx0 + 0.040, Math.Min(bx0 - 0.006, z.Iso[0]));
                        ix = (fx0 + fx1) / 2;
                        iy = z.Main[1] + z.MainH * 0.65;
                        s2 = Math.Min(scale, Math.Max(scale * 0.2, Math.Min(0.045 / Math.Max(iw, 1e-6), 0.070 / Math.Max(ih, 1e-6))));
                        o.Notes.Add("明细表较长（" + rows + " 行），轴测图空间偏紧，请人工微调位置");
                    }
                    if (s2 > 0 && Math.Abs(s2 - isoScale) > 1e-9) { try { iso.ScaleFactor = s2; SetViewScaleText(iso, s2); Idle(app); } catch { } }
                    Center(iso, ix, iy, true, true);
                    Idle(app);
                    ActivateDraftSheet(dft, sheet, app);
                    D.PartsList pl = probePl;
                    try {
                        ((dynamic)probePl).Delete();
                        Idle(app);
                        pl = dft.PartsLists.Add(iso, "SK-BOM", 1, 1);
                        Idle(app);
                        try { pl.SetOrigin(z.Width - 0.005, 0.0445); } catch { }
                        try { pl.MarkUnballoonedItems = false; } catch { }
                        Idle(app);
                    } catch { }
                    try { rows = pl.Rows.Count; } catch { }
                    o.Notes.Add("明细表 " + rows + " 行");
                    o.Required++; o.Covered++;
                    MeasurePartsListBounds(pl, z, rows, out bx0, out by1);
                    ClampBomBalloons(sheet, iso, z, bx0, by1, orthoRight);
                } catch (Exception e) { o.Notes.Add("明细表没生成：" + e.Message); o.Required++; }
                // 外形尺寸（在主/俯视图最终比例与位置定格后标注）：主视图 长 × 高，俯视图 宽
                Overall(w, main, true, o); Overall(w, main, false, o);
                if (below != null) Overall(w, below, false, o, true);
                o.Notes.Add("视图 范围 " + Math.Round(sx * 1000) + "×" + Math.Round(sy * 1000) + "×" + Math.Round(sz * 1000) + "；主视图 " + Describe(main) + (below != null ? "；俯视图 " + Describe(below) : "") + "；轴测 " + Describe(iso));
                // 装配不刻字：模板里那条刻字引线删掉
                ActivateDraftSheet(dft, sheet, app);
                RemoveUnboundEngravingBalloons(sheet);
                // Wave 4：装配图技术要求 + 交付门禁自查
                var asmRev = DrawingStandardsRules.DetectRevision(Path.GetFileNameWithoutExtension(asmPath));
                ApplyTechRequirements(dft, sheet, z, null, asmPath, asmRev, false, false, opt, o, true);
                if (restoreStyle.Length > 0) DwgWriter.SetActiveStyle(dft, restoreStyle);
                DwgWriter.ClearCollectionStyles(sheet);
                o.Dimensions = w.Created; o.Failed = w.Failed; o.Notes.AddRange(w.Notes);
                ActivateDraftSheet(dft, sheet, app);
                try { dft.UpdatePropertyTextCacheAndDisplay(); } catch { try { dft.UpdatePropertyTextDisplay(); } catch { } }
                if (opt.Save) o.Output = SaveAs(app, dft, asmPath, opt, o);
                Idle(app);
                RunStandardsPreflightAudit(dft, sheet, null, null, asmPath, asmRev, false, opt, o, true, asmPreSnap);
                o.Ok = true;
            } catch (Exception e) {
                o.Notes.Add("出图失败：" + e.Message);
                Log.Write("DrawingAssembly", e);
            } finally {
                bool closedDft = false;
                if (dft != null && (opt.Close || !o.Ok)) { try { dft.Close(false); closedDft = true; } catch { } }
                if (closedDft && prevActiveDoc != null && !ReferenceEquals(prevActiveDoc, dft)) { try { prevActiveDoc.Activate(); } catch { } }
                if (alertsChanged) { try { app.DisplayAlerts = oldAlerts; } catch { } }
            }
            return o;
        }

        static void MeasurePartsListBounds(D.PartsList pl, SheetZones z, int rows, out double bx0, out double by1){
            double sw = z != null ? z.Width : 0.297;
            double ox = sw - 0.005, oy = 0.0445;
            if (pl != null) {
                try { pl.GetOrigin(out ox, out oy); } catch { }
            }
            double totW = 0.0;
            if (pl != null) {
                try {
                    var cols = pl.Columns;
                    int cc = cols.Count;
                    for (int c = 1; c <= cc; c++) {
                        try {
                            var col = cols.Item(c);
                            if (col.Show) totW += col.Width;
                        } catch { }
                    }
                } catch { }
            }
            if (totW < 0.030) totW = sw * 0.42;
            double totH = 0.0;
            if (pl != null) {
                try {
                    int nhr = Math.Max(1, pl.NumberOfHeaderRows);
                    double hrh = pl.HeaderFixedRowHeight > 1e-4 ? pl.HeaderFixedRowHeight : 0.007;
                    double drh = pl.DataFixedRowHeight > 1e-4 ? pl.DataFixedRowHeight : 0.007;
                    totH = nhr * hrh + Math.Max(1, rows) * drh;
                } catch { }
            }
            if (totH < 0.014) totH = (Math.Max(1, rows) + 2) * 0.0072;
            bx0 = Math.Max(0.010, ox - totW);
            by1 = oy + totH;
        }

        static double MeasureOrthoRight(D.DrawingView main, D.DrawingView below, SheetZones z){
            double orthoRight = z != null ? z.Iso[0] : 0.262;
            try {
                var mb = IsoContourSheetBox(main);
                orthoRight = mb[2] + DrawingLayout.DimBand;
                if (below != null) {
                    var bb = IsoContourSheetBox(below);
                    orthoRight = Math.Max(orthoRight, bb[2] + DrawingLayout.DimBand);
                }
            } catch { }
            return orthoRight;
        }

        static bool ViewHasEdgeInBom(D.DrawingView v, double bx0, double by1){
            if (v == null) return false;
            try {
                var es = DrawingViewRead.Edges(v);
                for (int i = 0; i < es.Count; i++) {
                    var e = es[i];
                    if (e == null) continue;
                    double ex0, ey0, ex1, ey1;
                    if (e.Kind == DwgKind.Line) {
                        var p1 = DwgWriter.ToSheet(v, e.X1, e.Y1);
                        var p2 = DwgWriter.ToSheet(v, e.X2, e.Y2);
                        ex0 = Math.Min(p1[0], p2[0]); ex1 = Math.Max(p1[0], p2[0]);
                        ey0 = Math.Min(p1[1], p2[1]); ey1 = Math.Max(p1[1], p2[1]);
                    } else {
                        var p1 = DwgWriter.ToSheet(v, e.Cx - e.R, e.Cy - e.R);
                        var p2 = DwgWriter.ToSheet(v, e.Cx + e.R, e.Cy + e.R);
                        ex0 = Math.Min(p1[0], p2[0]); ex1 = Math.Max(p1[0], p2[0]);
                        ey0 = Math.Min(p1[1], p2[1]); ey1 = Math.Max(p1[1], p2[1]);
                    }
                    if (ex1 > bx0 - 0.0025 && ey0 < by1 + 0.0025) return true;
                }
            } catch { }
            return false;
        }

        static bool CheckOrthoHitsBom(D.DrawingView main, D.DrawingView below, double bx0, double by1){
            return ViewHasEdgeInBom(main, bx0, by1) || ViewHasEdgeInBom(below, bx0, by1);
        }

        // 外形尺寸：视图里最左、最右两条竖线（horizontal=true）或最下、最上两条横线之间的距离，摆在视图上方 / 左边
        static void Overall(DwgWriter w, D.DrawingView v, bool horizontal, DrawingOutcome o, bool isBelowView = false){
            o.Required++;
            try {
                var all = DrawingViewRead.Edges(v);
                var raw = all.Where(x => horizontal ? x.IsVertical : x.IsHorizontal).ToList();
                if (raw.Count < 2) return;
                var vBox = DrawingPlan.Box(all);
                double roughSpan = horizontal ? (vBox[2] - vBox[0]) : (vBox[3] - vBox[1]);
                double minLen = Math.Min(0.0020, roughSpan * 0.08);
                var e = raw.Where(x => x.Length >= minLen).ToList();
                if (e.Count < 2) e = raw;
                // 按 0.2mm 坐标桶聚合；在最外端桶内优先选离尺寸线所在侧（上方 y 大 / 左侧 x 小）更近的长边，避免从对侧最远角拉出超长延伸线
                Func<DwgEdge, double> nearSideKey = x => horizontal
                    ? -Math.Round(Math.Max(x.Y1, x.Y2) * 200.0)
                    : Math.Round(Math.Min(x.X1, x.X2) * 200.0);
                var a = horizontal ? e.OrderBy(x => Math.Round(x.X1 * 5000.0)).ThenBy(nearSideKey).ThenByDescending(x => x.Length).First()
                                   : e.OrderBy(x => Math.Round(x.Y1 * 5000.0)).ThenBy(nearSideKey).ThenByDescending(x => x.Length).First();
                var b = horizontal ? e.OrderByDescending(x => Math.Round(x.X1 * 5000.0)).ThenBy(nearSideKey).ThenByDescending(x => x.Length).First()
                                   : e.OrderByDescending(x => Math.Round(x.Y1 * 5000.0)).ThenBy(nearSideKey).ThenByDescending(x => x.Length).First();
                double span = horizontal ? Math.Abs(b.X1 - a.X1) : Math.Abs(b.Y1 - a.Y1);
                if (span < 1e-4) return;
                if (w.Distance(v, a, b, horizontal, horizontal ? 0.0115 : 0.0085, vBox, !horizontal && isBelowView)) o.Covered++;
            } catch (Exception ex) { Log.Write("DrawingOverall", ex); }
        }

        static void NormalizeBomBalloonAppearance(S.Balloon b){
            if (b == null) return;
            try { b.BalloonSize = 2.0; } catch { }
            try {
                var st = b.Style;
                double sh = st != null ? st.Height : 0.0;
                if (sh > 1e-4) b.TextScale = Math.Round(0.0025 / sh, 3);
                else b.TextScale = 1.0;
            } catch { }
        }

        // BOM 明细表在轴测图二次缩放/挪位后，天工原生自动生成的件号球标常侵入 BOM 明细表或右上角公差表，此处按 0-based Vertex / KeyPoint 闭环拉回轴测左右净空走廊并自动错开高度
        static void ClampBomBalloons(D.Sheet sheet, D.DrawingView iso, SheetZones z, double bx0, double by1, double orthoRight = 0.0){
            if (sheet == null || iso == null || z == null) return;
            try {
                var ib = IsoContourSheetBox(iso);
                double isoMidX = (ib[0] + ib[2]) * 0.5;
                double tolX = string.Equals(z.Name, "A4", StringComparison.OrdinalIgnoreCase) ? 0.214 : 0.298;
                double tolY = z.Height - 0.038;
                var usedHeads = new List<double[]>();
                var bs = (S.Balloons)sheet.Balloons;

                // 先记录所有已在安全区内的件号球标头位置，供后续挪位球标防叠避让
                var needMove = new List<Tuple<S.Balloon, double, double, double, double, int>>();
                for (int i = 1; i <= bs.Count; i++) {
                    try {
                        var b = bs.Item(i);
                        string txt = ""; try { txt = b.BalloonText ?? ""; } catch { }
                        if (txt.Contains("刻字")) continue;
                        double rx0, ry0, rx1, ry1;
                        b.Range(out rx0, out ry0, out rx1, out ry1);
                        double k0x = isoMidX, k0y = (ib[1] + ib[3]) * 0.5;
                        int kc = 0; try { kc = b.KeyPointCount; } catch { }
                        if (kc >= 1) {
                            double kz; F.KeyPointType kt; int kh;
                            try { b.GetKeyPoint(0, out k0x, out k0y, out kz, out kt, out kh); } catch { }
                        }
                        // 找出离箭头点 KP[0] 最远的关键点作为真实球标圆头坐标（b.Range 含整条引线，不能直接取 Range 中心）
                        double hx = Math.Abs(rx0 - k0x) > Math.Abs(rx1 - k0x) ? rx0 : rx1;
                        double hy = Math.Abs(ry0 - k0y) > Math.Abs(ry1 - k0y) ? ry0 : ry1;
                        int headKp = -1;
                        double bestD2 = -1;
                        for (int ki = 1; ki < kc; ki++) {
                            try {
                                double kx, ky, kz; F.KeyPointType kt; int kh;
                                b.GetKeyPoint(ki, out kx, out ky, out kz, out kt, out kh);
                                double d2 = (kx - k0x) * (kx - k0x) + (ky - k0y) * (ky - k0y);
                                if (d2 > bestD2) { bestD2 = d2; hx = kx; hy = ky; headKp = ki; }
                            } catch { }
                        }
                        bool outSheet = rx0 < 0.007 || ry0 < 0.046 || rx1 > z.Width - 0.007 || ry1 > z.Height - 0.007;
                        bool inBom = (hx > bx0 - 0.004 && hy < by1 + 0.006) || (rx1 > bx0 - 0.002 && ry0 < by1 + 0.002);
                        bool inTol = (hx > tolX - 0.004 && hy > tolY - 0.004) || (rx1 > tolX && ry1 > tolY);
                        if (!outSheet && !inBom && !inTol) {
                            NormalizeBomBalloonAppearance(b);
                            usedHeads.Add(new[] { hx, hy });
                        } else {
                            needMove.Add(Tuple.Create(b, k0x, k0y, hx, hy, headKp));
                        }
                    } catch { }
                }

                foreach (var item in needMove.OrderByDescending(t => t.Item3)) {
                    var b = item.Item1;
                    double k0x = item.Item2, k0y = item.Item3, hx = item.Item4, hy = item.Item5;
                    int headKp = item.Item6;
                    bool preferRight = k0x >= isoMidX && (ib[2] + 0.014 <= z.Width - 0.010);
                    double rightX = Math.Min(z.Width - 0.012, Math.Max(ib[2] + 0.015, k0x + 0.014));
                    double leftMinX = Math.Max(0.016, orthoRight > 0.020 ? orthoRight + 0.005 : 0.016);
                    double leftX = Math.Max(leftMinX, ib[0] - 0.014);
                    double nx = preferRight ? rightX : leftX;
                    if (!preferRight && nx > ib[0] - 0.006 && ib[2] + 0.014 <= z.Width - 0.010) {
                        nx = rightX;
                    }
                    double minY = (nx > bx0 - 0.008) ? (by1 + 0.018) : 0.056;
                    double rawMaxY = (nx > tolX - 0.005) ? (tolY - 0.008) : (z.Height - 0.012);
                    double maxY = Math.Min(rawMaxY, Math.Max(minY + 0.016, ib[3] + 0.018));
                    if (maxY < minY + 0.004) maxY = minY + 0.004;
                    double baseY = Math.Max(minY, Math.Min(maxY, k0y));
                    double ny = baseY;
                    bool foundSlot = false;
                    double[] colShifts = preferRight ? new[] { 0.0, 0.010, -0.010 } : new[] { 0.0, -0.010, 0.010 };
                    double[] offsetsY = { 0.0, 0.009, -0.009, 0.018, -0.018, 0.027, -0.027, 0.036, -0.036, 0.045, -0.045, 0.054, -0.054, 0.063, -0.063 };
                    for (int ci = 0; ci < colShifts.Length && !foundSlot; ci++) {
                        double cx = nx + colShifts[ci];
                        if (cx < leftMinX || cx > z.Width - 0.011) continue;
                        double cMinY = (cx > bx0 - 0.008) ? (by1 + 0.018) : 0.056;
                        double cMaxY = Math.Min((cx > tolX - 0.005) ? (tolY - 0.008) : (z.Height - 0.012), Math.Max(cMinY + 0.016, ib[3] + 0.022));
                        for (int oi = 0; oi < offsetsY.Length; oi++) {
                            double cy = baseY + offsetsY[oi];
                            if (cy < cMinY || cy > cMaxY) continue;
                            if (cx > ib[0] - 0.005 && cx < ib[2] + 0.005 && cy > ib[1] - 0.005 && cy < ib[3] + 0.005) continue;
                            if (!usedHeads.Any(u => Math.Abs(u[0] - cx) < 0.0085 && Math.Abs(u[1] - cy) < 0.0085)) {
                                nx = cx;
                                ny = cy;
                                foundSlot = true;
                                break;
                            }
                        }
                    }

                    double rx0, ry0, rx1, ry1;
                    b.Range(out rx0, out ry0, out rx1, out ry1);
                    Func<double, double, double, double, bool> isClearAfterMove = (tx0, ty0, tx1, ty1) => {
                        if (Math.Abs(tx0 - rx0) + Math.Abs(ty0 - ry0) + Math.Abs(tx1 - rx1) + Math.Abs(ty1 - ry1) <= 5e-4) return false;
                        if (tx0 < 0.007 || ty0 < 0.046 || tx1 > z.Width - 0.007 || ty1 > z.Height - 0.007) return false;
                        if (tx1 > bx0 - 0.002 && ty0 < by1 + 0.003) return false;
                        if (tx1 > tolX - 0.002 && ty1 > tolY - 0.002) return false;
                        return true;
                    };
                    bool moved = false;
                    int vc = 0; try { vc = b.VertexCount; } catch { }
                    // 天工 Balloon.SetVertex 在不同版本上存在 0-based 与 1-based 差异，逐项独立尝试并实测移出禁区确认真正生效
                    if (vc >= 1) {
                        for (int vi = 0; vi <= vc && !moved; vi++) {
                            try {
                                b.SetVertex(vi, nx, ny, 0);
                                double tx0, ty0, tx1, ty1; b.Range(out tx0, out ty0, out tx1, out ty1);
                                moved = isClearAfterMove(tx0, ty0, tx1, ty1);
                            } catch { }
                        }
                    }
                    if (!moved && headKp >= 1) {
                        try {
                            b.SetKeyPoint(headKp, nx, ny, 0);
                            double tx0, ty0, tx1, ty1; b.Range(out tx0, out ty0, out tx1, out ty1);
                            moved = isClearAfterMove(tx0, ty0, tx1, ty1);
                        } catch { }
                    }
                    if (!moved) {
                        try {
                            b.AddVertex(nx, ny, 0);
                            double tx0, ty0, tx1, ty1; b.Range(out tx0, out ty0, out tx1, out ty1);
                            moved = isClearAfterMove(tx0, ty0, tx1, ty1);
                        } catch { }
                    }
                    if (!moved) {
                        try {
                            b.Move(hx, hy, nx, ny);
                            double tx0, ty0, tx1, ty1; b.Range(out tx0, out ty0, out tx1, out ty1);
                            moved = isClearAfterMove(tx0, ty0, tx1, ty1);
                        } catch { }
                    }
                    // 天工 PartsList 自动球标（LinkToPartsList=True）在部分版本上锁定原折点忽略 SetVertex/Move：
                    // 直接在原箭头落点 KP[0] 绑定最近轴测图边线重建等样式球标至净空坐标 (nx, ny) 并删除冲突原球标。
                    if (!moved) {
                        try {
                            var nearest = FindNearestViewEdgeToSheetPt(iso, k0x, k0y);
                            if (nearest != null && nearest.Tag != null) {
                                string dispTxt = "";
                                try { dispTxt = b.BalloonDisplayedText; } catch { }
                                if (string.IsNullOrEmpty(dispTxt)) { try { dispTxt = b.BalloonText ?? ""; } catch { } }
                                if (!string.IsNullOrEmpty(dispTxt)) {
                                    var bType = S.DimBalloonTypeConstants.igDimBalloonLowerLine;
                                    double bSize = 2.0;
                                    int bCallout = 0;
                                    string stName = "";
                                    try { bType = b.BalloonType; } catch { }
                                    try { bSize = b.BalloonSize; } catch { }
                                    try { bCallout = b.Callout; } catch { }
                                    try { if (b.Style != null) stName = b.Style.Name ?? ""; } catch { }
                                    var nb = bs.AddByTerminator(DwgWriter.Ref(iso, nearest.Tag), k0x, k0y, 0, false);
                                    if (!string.IsNullOrEmpty(stName)) DwgWriter.EnsureStyle(nb, stName);
                                    try { nb.Callout = bCallout; } catch { }
                                    try { nb.BalloonType = bType; } catch { }
                                    try { nb.BalloonSize = bSize; } catch { }
                                    try { nb.Leader = true; nb.BreakLine = false; } catch { }
                                    nb.BalloonText = dispTxt;
                                    nb.AddVertex(nx, ny, 0);
                                    NormalizeBomBalloonAppearance(nb);
                                    b.Delete();
                                }
                            }
                        } catch (Exception rex) { Log.Write("DrawingRecreateBomBalloon", rex); }
                    } else {
                        NormalizeBomBalloonAppearance(b);
                    }
                    usedHeads.Add(new[] { nx, ny });
                }
            } catch (Exception ex) { Log.Write("DrawingClampBomBalloons", ex); }
        }

        static DwgEdge FindNearestViewEdgeToSheetPt(D.DrawingView v, double sx, double sy){
            if (v == null) return null;
            DwgEdge best = null;
            double bestD2 = double.MaxValue;
            try {
                var es = DrawingViewRead.Edges(v);
                for (int i = 0; i < es.Count; i++) {
                    var e = es[i];
                    if (e == null || e.Tag == null) continue;
                    double d2;
                    if (e.Kind == DwgKind.Line) {
                        var p1 = DwgWriter.ToSheet(v, e.X1, e.Y1);
                        var p2 = DwgWriter.ToSheet(v, e.X2, e.Y2);
                        double vx = p2[0] - p1[0], vy = p2[1] - p1[1];
                        double len2 = vx * vx + vy * vy;
                        double t = len2 > 1e-12 ? Math.Max(0.0, Math.Min(1.0, ((sx - p1[0]) * vx + (sy - p1[1]) * vy) / len2)) : 0.0;
                        double qx = p1[0] + t * vx, qy = p1[1] + t * vy;
                        d2 = (sx - qx) * (sx - qx) + (sy - qy) * (sy - qy);
                    } else {
                        var pc = DwgWriter.ToSheet(v, e.Cx, e.Cy);
                        var pr = DwgWriter.ToSheet(v, e.Cx + e.R, e.Cy);
                        double rSheet = Math.Abs(pr[0] - pc[0]);
                        double dc = Math.Sqrt((sx - pc[0]) * (sx - pc[0]) + (sy - pc[1]) * (sy - pc[1]));
                        d2 = (dc - rSheet) * (dc - rSheet);
                    }
                    if (d2 < bestD2) { bestD2 = d2; best = e; }
                }
            } catch { }
            return best;
        }

        // .asm 型材框架（如 SK26.01-SD-15-017 / 018 / 006）与方管焊接架（如 009）制造加工图管线：
        // 不插 BOM 明细表、不删刻字，自动隐藏型材架上的地脚/附件，量取真实三维框后输出完整正投影坐标串、规格说明与钝角刻字。
        static void BuildAssemblyFrameDrawing(F.Application app, D.DraftDocument dft, D.Sheet sheet, D.ModelLink link,
            string asmPath, AssemblyFrameFacts af, AssemblyDrawingRole asmRole, SheetZones z,
            string origActiveStyle, string dimStyle, string restoreStyle, DrawingOptions opt, DrawingOutcome o,
            PreLinkPropAuditSnapshot preSnap = null){
            bool isAluFrame = asmRole == AssemblyDrawingRole.AluminumProfileFrame;
            string roleLabel = isAluFrame ? "铝型材框架" : "焊接骨架/焊件";
            o.Notes.Add("装配分流 已自动识别为「" + roleLabel + "」加工图（输出制造坐标与刻字，跳过 BOM 明细表）");

            const double s0 = 0.1;
            var main = sheet.DrawingViews.AddAssemblyView(link, D.ViewOrientationConstants.igFrontView, s0,
                z.Main[0] + z.MainW * 0.35, z.Main[1] + z.MainH * 0.65, D.AssemblyDrawingViewTypeConstants.seAssemblyDesignedView);
            main.SetViewOrientation(0, -1, 0, 1, 0, 0);
            try { main.Update(); } catch { }
            Idle(app);
            int hiddenAcc = 0;
            if (isAluFrame) {
                hiddenAcc = HideNonProfileMembersInView(main, app);
                if (hiddenAcc > 0) o.Notes.Add("视图 已在型材框架视图中自动隐藏 " + hiddenAcc + " 个非型材附件实例（如地脚/护罩/线槽）");
            }
            var eFront = DrawingViewRead.Edges(main);
            if (eFront.Count == 0)
                throw new InvalidOperationException("框架主视图未投影出任何有效边线（装配为空或子零件全部缺失），已中止保存。");
            var bFront = DrawingPlan.Box(eFront);
            double sx = bFront[2] - bFront[0], sz = bFront[3] - bFront[1];

            main.SetViewOrientation(0, 0, 1, 1, 0, 0);
            try { main.Update(); } catch { }
            Idle(app);
            var eTop = DrawingViewRead.Edges(main);
            double sy = eTop.Count > 0 ? (DrawingPlan.Box(eTop)[3] - DrawingPlan.Box(eTop)[1]) : 0;
            if (sx < 1e-4 || sz < 1e-4) throw new InvalidOperationException("无法测量框架有效外形尺寸。");
            if (sy < 1e-4) sy = Math.Min(sx, sz);

            double[] worldRange;
            List<ModelHole> holes;
            DrawingModelRead.ReadAssemblyWorldGeometry(link.ModelDocument, isAluFrame, out worldRange, out holes);
            if (worldRange != null) {
                double wx = worldRange[3] - worldRange[0], wy = worldRange[4] - worldRange[1], wz = worldRange[5] - worldRange[2];
                if (wx > 1e-4 && wy > 1e-4 && wz > 1e-4) {
                    sx = wx; sy = wy; sz = wz;
                } else {
                    worldRange = null;
                }
            }

            var facts = new ModelFacts {
                IsAssemblyFabrication = true,
                PartKind = DrawingPartKind.ProfileFrame,
                Size = new[] { sx, sy, sz },
                FaceArea = new[] { sy * sz, sx * sz, sx * sy },
                Steps = new[] { 6, 6, 6 },
                ModelName = Path.GetFileName(asmPath),
                PartDisplayName = af.PartName ?? "",
                Material = !string.IsNullOrEmpty(af.Material)
                    ? af.Material
                    : (isAluFrame ? "自制铝型材" : DrawingStandardsRules.InferWeldmentMaterial(af)),
                SurfaceTreatment = !string.IsNullOrEmpty(af.SurfaceTreatment)
                    ? af.SurfaceTreatment
                    : (isAluFrame ? "无" : ""),
                HeatTreatment = af.HeatTreatment ?? "",
                ProcessCategory = isAluFrame ? DrawingProcessCategory.AluminumProfileFrame : DrawingProcessCategory.Weldment,
                MaterialFamily = isAluFrame
                    ? DrawingMaterialFamily.AluminumProfile
                    : DrawingStandardsRules.ClassifyMaterial(af.Material, (af.PartName ?? "") + " " + (af.FileStem ?? "")),
                ProfileSectionMm = DrawingStandardsRules.InferProfileSectionMm(af)
            };
            if (facts.MaterialFamily == DrawingMaterialFamily.Unknown && !isAluFrame) {
                facts.MaterialFamily = DrawingMaterialFamily.CarbonSteel;
            }
            facts.FrameSpecNote = DrawingStandardsRules.InferFrameMaterialSpecNote(af, facts.ProcessCategory);
            foreach (var h in holes) {
                if (h == null) continue;
                int hk = Math.Abs(h.Axis.X) > 0.9998 ? 0 : (Math.Abs(h.Axis.Y) > 0.9998 ? 1 : (Math.Abs(h.Axis.Z) > 0.9998 ? 2 : -1));
                if (hk >= 0) facts.Holes[hk]++;
            }
            DrawingLayout.Mouths(facts, holes, worldRange);

            var specs = DrawingLayout.Choose(facts);
            double iw, ih;
            DrawingLayout.IsoBox(facts.Size, out iw, out ih);
            var lay = DrawingLayout.ArrangeForSheet(specs, z, iw, ih);
            o.Sheet = lay.Zones.Name;
            o.Scale = DrawingPlan.ScaleText(lay.Scale);

            var stylesAvail = DwgWriter.AvailableStyles(dft);
            string engraveStyle = DrawingStyleRules.EngravingStyle(stylesAvail, lay.Zones.Name);
            string centerStyle = DrawingStyleRules.CenterMarkStyle(stylesAvail, lay.Zones.Name);
            try {
                if (lay.Scale >= 1) sheet.SheetSetup.SetScale(lay.Scale, 1);
                else sheet.SheetSetup.SetScale(1, Math.Round(1 / lay.Scale, 3));
            } catch { }

            var views = new Dictionary<DwgViewRole, D.DrawingView>();
            var mainSpec = lay.Get(DwgViewRole.Main);
            var dMain = Unit(mainSpec.Axis, mainSpec.Sign);
            var xMain = Unit(mainSpec.Horizontal, mainSpec.HorzSign);
            main.ScaleFactor = lay.Scale;
            main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
            SetViewScaleText(main, lay.Scale);
            try { main.Update(); } catch { }
            Idle(app);
            Center(main, mainSpec.X, mainSpec.Y, true, true);
            views[DwgViewRole.Main] = main;

            var belowSpec = lay.Get(DwgViewRole.Below);
            if (belowSpec != null) {
                try {
                    var vb = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldDown, belowSpec.X, belowSpec.Y);
                    Idle(app);
                    if (isAluFrame) HideNonProfileMembersInView(vb, app);
                    SetViewScaleText(vb, lay.Scale);
                    Center(vb, belowSpec.X, belowSpec.Y, false, true);
                    views[DwgViewRole.Below] = vb;
                } catch (Exception e) { o.Notes.Add("俯视图建不出来：" + e.Message); }
            }

            var rightSpec = lay.Get(DwgViewRole.Right);
            if (rightSpec != null) {
                try {
                    var vr = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldRight, rightSpec.X, rightSpec.Y);
                    Idle(app);
                    if (isAluFrame) HideNonProfileMembersInView(vr, app);
                    SetViewScaleText(vr, lay.Scale);
                    Center(vr, rightSpec.X, rightSpec.Y, true, false);
                    // 焊件端视图可见性复核（如大底板 300×150 与小顶板 150×150 立柱）：若小端板上的孔被大端板遮挡，翻转水平朝向使两端孔同时完全可见
                    if (!isAluFrame && DrawingViewRead.HiddenCircleCount(vr) > 0) {
                        int vis0 = DrawingViewRead.Edges(vr).Count(ed => ed.Kind == DwgKind.Circle);
                        try {
                            vr.Delete();
                            mainSpec.HorzSign = -mainSpec.HorzSign;
                            xMain = Unit(mainSpec.Horizontal, mainSpec.HorzSign);
                            main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
                            main.Update(); Idle(app); Center(main, mainSpec.X, mainSpec.Y, true, true);
                            if (views.ContainsKey(DwgViewRole.Below) && belowSpec != null) {
                                try { views[DwgViewRole.Below].Delete(); } catch { }
                                var vb2 = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldDown, belowSpec.X, belowSpec.Y);
                                Idle(app); SetViewScaleText(vb2, lay.Scale); Center(vb2, belowSpec.X, belowSpec.Y, false, true);
                                views[DwgViewRole.Below] = vb2;
                            }
                            vr = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldRight, rightSpec.X, rightSpec.Y);
                            Idle(app); SetViewScaleText(vr, lay.Scale); Center(vr, rightSpec.X, rightSpec.Y, true, false);
                            int vis1 = DrawingViewRead.Edges(vr).Count(ed => ed.Kind == DwgKind.Circle);
                            if (vis1 < vis0) {
                                vr.Delete();
                                mainSpec.HorzSign = -mainSpec.HorzSign;
                                xMain = Unit(mainSpec.Horizontal, mainSpec.HorzSign);
                                main.SetViewOrientation(dMain.X, dMain.Y, dMain.Z, xMain.X, xMain.Y, xMain.Z);
                                main.Update(); Idle(app); Center(main, mainSpec.X, mainSpec.Y, true, true);
                                if (views.ContainsKey(DwgViewRole.Below) && belowSpec != null) {
                                    try { views[DwgViewRole.Below].Delete(); } catch { }
                                    var vb3 = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldDown, belowSpec.X, belowSpec.Y);
                                    Idle(app); SetViewScaleText(vb3, lay.Scale); Center(vb3, belowSpec.X, belowSpec.Y, false, true);
                                    views[DwgViewRole.Below] = vb3;
                                }
                                vr = sheet.DrawingViews.AddByFold(main, D.FoldTypeConstants.igFoldRight, rightSpec.X, rightSpec.Y);
                                Idle(app); SetViewScaleText(vr, lay.Scale); Center(vr, rightSpec.X, rightSpec.Y, true, false);
                            }
                        } catch { }
                    }
                    views[DwgViewRole.Right] = vr;
                } catch (Exception e) { o.Notes.Add("左视图建不出来：" + e.Message); }
            }

            var isoSpec = lay.Get(DwgViewRole.Iso);
            D.DrawingView iso = null;
            if (isoSpec != null) {
                try {
                    iso = sheet.DrawingViews.AddAssemblyView(link, IsoOrientation(dMain, xMain, main), lay.IsoScale,
                        isoSpec.X, isoSpec.Y, D.AssemblyDrawingViewTypeConstants.seAssemblyDesignedView);
                    Idle(app);
                    if (isAluFrame) HideNonProfileMembersInView(iso, app);
                    SetViewScaleText(iso, lay.IsoScale);
                    try { iso.Defaults_ShowTangentEdges = false; } catch { }
                    Idle(app);
                    Center(iso, isoSpec.X, isoSpec.Y, true, true);
                    views[DwgViewRole.Iso] = iso;
                } catch (Exception e) { o.Notes.Add("轴测图建不出来：" + e.Message); }
            }
            o.Views = views.Count;

            var w = new DwgWriter(sheet, dft, dimStyle);
            w.Space = new DwgSpace(lay.Zones);
            if (iso != null) {
                var ib = IsoContourSheetBox(iso);
                w.Space.AddView(new[] { ib[0] - 0.003, ib[1] - 0.003, ib[2] + 0.003, ib[3] + 0.003 });
            }

            var range = worldRange ?? new[] { 0.0, 0.0, 0.0, sx, sy, sz };
            var letters = new DrawingLetterAllocator();
            string primaryDatum = letters.AllocateDatum();
            var revInfo = DrawingStandardsRules.DetectRevision(Path.GetFileNameWithoutExtension(asmPath));
            var datum3D = ModelDatum3D.Compute(range, facts, holes, mainSpec);
            Wave2Carry wave2;
            bool hasPrecisionFit, hasMachinedDatumOnWeld;
            Annotate(dft, sheet, w, views, lay, holes, range, facts, datum3D, opt, centerStyle, null, letters, primaryDatum, app, o, out wave2, out hasPrecisionFit, out hasMachinedDatumOnWeld);
            foreach (var kv in views) o.Notes.Add("视图 " + kv.Key + " " + Describe(kv.Value));

            if (!DrawingStandardsRules.ShouldSuppressAutoCenterMarks(facts.ProcessCategory, false)) {
                if (centerStyle.Length > 0) DwgWriter.SetActiveStyle(dft, centerStyle);
                try {
                    foreach (var kv in views) {
                        if (kv.Key != DwgViewRole.Iso) RetrieveCenters(kv.Value, centerStyle);
                    }
                } finally {
                    if (dimStyle.Length > 0) DwgWriter.ApplySheetStyle(dft, sheet, dimStyle);
                    else if (restoreStyle.Length > 0) DwgWriter.SetActiveStyle(dft, restoreStyle);
                }
            }

            if (!string.IsNullOrEmpty(facts.FrameSpecNote)) {
                PlaceFrameMaterialSpecNote(sheet, lay.Zones, w.Space, facts.FrameSpecNote, o);
            }
            bool weldTablePlaced = PlaceWeldHeightTable(dft, sheet, w, lay.Zones, facts, opt, o);
            if (facts.ProcessCategory == DrawingProcessCategory.Weldment && opt.AutoTechRequirements && !weldTablePlaced) {
                o.Notes.Add("焊接规范 图面空间紧凑，未自动放置「焊高对照表」，请人工在空位补附");
            }
            ActivateDraftSheet(dft, sheet, app);
            bool hasFrameEngraving = false;
            if (iso != null) {
                hasFrameEngraving = Engrave(dft, sheet, iso, lay.Zones, w.Space, Path.GetFileNameWithoutExtension(asmPath), engraveStyle, restoreStyle, dimStyle.Length > 0, o);
            } else {
                RemoveUnboundEngravingBalloons(sheet);
                if (restoreStyle.Length > 0) DwgWriter.SetActiveStyle(dft, restoreStyle);
            }
            ApplyTechRequirements(dft, sheet, lay.Zones, facts, asmPath, revInfo, hasPrecisionFit, hasMachinedDatumOnWeld, opt, o, false, hasFrameEngraving);
            DwgWriter.ClearCollectionStyles(sheet);
            o.Dimensions = w.Created;
            o.Failed = w.Failed;
            o.Notes.AddRange(w.Notes);
            BindAssemblyMaterialInTitleBlock(dft, sheet, link.ModelDocument);
            if (!HasNonEmptyCustomProperty(link.ModelDocument, "材料")) facts.Material = "";
            ActivateDraftSheet(dft, sheet, app);
            try { dft.UpdatePropertyTextCacheAndDisplay(); } catch { try { dft.UpdatePropertyTextDisplay(); } catch { } }
            if (opt.Save) o.Output = SaveAs(app, dft, asmPath, opt, o);
            Idle(app);
            RunStandardsPreflightAudit(dft, sheet, facts, holes, asmPath, revInfo, hasPrecisionFit, opt, o, false, preSnap);
            o.Ok = true;
        }

        static int HideNonProfileMembersInView(D.DrawingView v, F.Application app){
            if (v == null) return 0;
            var hidden = new List<D.ModelMember>();
            try {
                CollectAndHideNonProfileMembers(v.ModelMembers, hidden, 0);
                if (hidden.Count > 0) {
                    try { v.Update(); } catch { }
                    Idle(app);
                    // 安全兜底：若误把全部零件隐藏导致视图变空，立即无损恢复
                    if (DrawingViewRead.Edges(v).Count == 0) {
                        foreach (var mm in hidden) {
                            try { mm.DisplayPart = true; } catch { }
                            try { mm.DisplayType = D.ModelMemberDisplayTypeConstants.seShowPart; } catch { }
                        }
                        hidden.Clear();
                        try { v.Update(); } catch { }
                        Idle(app);
                    }
                }
            } catch (Exception e) { Log.Write("DrawingHideNonProfile", e); }
            return hidden.Count;
        }

        static void CollectAndHideNonProfileMembers(D.ModelMembers mms, List<D.ModelMember> hidden, int depth){
            if (mms == null || depth > 5) return;
            int n = 0; try { n = mms.Count; } catch { return; }
            for (int i = 1; i <= n; i++) {
                D.ModelMember mm = null;
                try { mm = mms.Item(i); } catch { continue; }
                if (mm == null) continue;
                string fn = ""; try { fn = mm.FileName ?? ""; } catch { }
                string cn = ""; try { cn = mm.ComponentName ?? ""; } catch { }
                D.ModelMemberComponentTypeConstants ct = D.ModelMemberComponentTypeConstants.sePartMemberType;
                bool gotCt = false;
                try { ct = mm.ComponentType; gotCt = true; } catch { }

                if ((gotCt && ct == D.ModelMemberComponentTypeConstants.seAssemblyMemberType)
                    || fn.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) {
                    try { CollectAndHideNonProfileMembers(mm.ModelMembers, hidden, depth + 1); } catch { }
                    continue;
                }
                string ctName = gotCt ? ct.ToString() : "";
                bool isPartNode = ctName.IndexOf("Part", StringComparison.OrdinalIgnoreCase) >= 0
                    || ctName.IndexOf("SheetMetal", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isPartNode) continue;

                if (DrawingStandardsRules.ShouldHideInProfileFrameView(fn, cn)) {
                    bool ok = false;
                    try { mm.DisplayPart = false; ok = true; } catch { }
                    try { mm.DisplayType = D.ModelMemberDisplayTypeConstants.seHidePart; ok = true; } catch { }
                    if (ok) hidden.Add(mm);
                }
            }
        }

        static void FlushSheetDimensionDisplay(D.DraftDocument dft){
            if (dft == null) return;
            try {
                foreach (D.Sheet sh in dft.Sheets) {
                    string sec = ""; try { sec = sh.SectionType.ToString(); } catch { }
                    if (sec != "igWorkingSection") continue;
                    var ds = (S.Dimensions)sh.Dimensions;
                    int n = ds.Count;
                    for (int i = 1; i <= n; i++) {
                        try { double a, b, c, d; ds.Item(i).Range(out a, out b, out c, out d); } catch { }
                    }
                }
            } catch { }
        }

        static string ResolveTargetPath(string modelPath, DrawingOptions opt){
            string dir = string.IsNullOrEmpty(opt.OutputDir) ? Path.GetDirectoryName(modelPath) : opt.OutputDir;
            if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException("无法确定工程图输出目录。");
            string name = !string.IsNullOrEmpty(opt.OutputName) ? opt.OutputName : Path.GetFileNameWithoutExtension(modelPath);
            string target = Path.Combine(dir, name + ".dft");
            if (File.Exists(target) && !opt.Overwrite) target = Path.Combine(dir, name + "(自动).dft");
            if (File.Exists(target) && !opt.Overwrite) {
                int k = 2;
                while (File.Exists(Path.Combine(dir, name + "(自动" + k + ").dft"))) k++;
                target = Path.Combine(dir, name + "(自动" + k + ").dft");
            }
            return target;
        }

        static void CheckTargetNotOpen(F.Application app, string target){
            if (app == null || string.IsNullOrEmpty(target)) return;
            try {
                string full = Path.GetFullPath(target);
                int n = app.Documents.Count;
                for (int i = 1; i <= n; i++) {
                    try {
                        string openPath = (string)((dynamic)app.Documents.Item(i)).FullName;
                        if (!string.IsNullOrEmpty(openPath) && string.Equals(Path.GetFullPath(openPath), full, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("目标工程图正在天工中打开，无法覆盖：" + Path.GetFileName(target) + "（请先关闭该工程图或取消勾选「覆盖」）。");
                    } catch (InvalidOperationException) { throw; }
                    catch { }
                }
            } catch (InvalidOperationException) { throw; }
            catch { }
        }

        static string SaveAs(F.Application app, D.DraftDocument dft, string modelPath, DrawingOptions opt, DrawingOutcome o){
            string target = ResolveTargetPath(modelPath, opt);
            string dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (opt.Overwrite) CheckTargetNotOpen(app, target);
            string name = Path.GetFileNameWithoutExtension(target);
            FlushSheetDimensionDisplay(dft);
            dft.SaveAs(target);
            string pdfDir = !string.IsNullOrEmpty(opt.PdfDir) ? opt.PdfDir : (opt.ExportSameDirPdf ? dir : "");
            if (!string.IsNullOrEmpty(pdfDir)) {
                object old = null;
                bool gotOld = false;
                try {
                    if (!Directory.Exists(pdfDir)) Directory.CreateDirectory(pdfDir);
                    app.GetGlobalParameter(F.ApplicationGlobalConstants.seApplicationGlobalDraftSaveAsPDFSheetOptions, ref old);
                    gotOld = true;
                    app.SetGlobalParameter(F.ApplicationGlobalConstants.seApplicationGlobalDraftSaveAsPDFSheetOptions, 1);
                    string pdfPath = Path.Combine(pdfDir, name + ".pdf");
                    dft.SaveCopyAs(pdfPath);
                    if (opt.ExportSameDirPdf && string.IsNullOrEmpty(opt.PdfDir)) o.Notes.Add("PDF 已同步导出：" + name + ".pdf");
                } catch (Exception e) {
                    o.Notes.Add("PDF 没导出：" + e.Message);
                } finally {
                    if (gotOld) { try { app.SetGlobalParameter(F.ApplicationGlobalConstants.seApplicationGlobalDraftSaveAsPDFSheetOptions, old); } catch { } }
                }
            }
            return target;
        }

        static D.ViewOrientationConstants IsoOrientation(V3 main, V3 xMain = default(V3), D.DrawingView mainView = null){
            var c = new[] {
                new { O = D.ViewOrientationConstants.igTopFrontRightView, V = new V3(1, -1, 1), U = new V3(0.70710678, 0.70710678, 0) },
                new { O = D.ViewOrientationConstants.igTopFrontLeftView,  V = new V3(-1, -1, 1), U = new V3(0.70710678, -0.70710678, 0) },
                new { O = D.ViewOrientationConstants.igTopBackRightView,  V = new V3(1, 1, 1), U = new V3(-0.70710678, 0.70710678, 0) },
                new { O = D.ViewOrientationConstants.igTopBackLeftView,   V = new V3(-1, 1, 1), U = new V3(-0.70710678, -0.70710678, 0) }
            };
            // 若主视图中存在明显主导斜边（如 45° 角垫片主斜边），提取其在三维空间的方向，使轴测图屏幕水平轴 U 与之对齐呈横向舒展
            V3 domEdge3D = new V3(0, 0, 0);
            bool hasDomSlant = false;
            if (mainView != null && xMain.Length > 0.5) {
                try {
                    var yMain = main.Unit().Cross(xMain.Unit());
                    var slants = DrawingViewRead.Edges(mainView)
                        .Where(e => e != null && e.Kind == DwgKind.Line && !e.IsHorizontal && !e.IsVertical)
                        .OrderByDescending(e => e.Length).ToList();
                    if (slants.Count > 0 && slants[0].Length > 0.025) {
                        var s0 = slants[0];
                        double dx = s0.X2 - s0.X1, dy = s0.Y2 - s0.Y1;
                        double len = Math.Sqrt(dx * dx + dy * dy);
                        if (len > 1e-6) {
                            domEdge3D = (xMain.Unit() * (dx / len) + yMain * (dy / len)).Unit();
                            hasDomSlant = true;
                        }
                    }
                } catch { }
            }
            var best = c[0];
            double bestScore = double.MinValue;
            foreach (var k in c) {
                double d = k.V.Dot(main);
                double horizAlign = hasDomSlant ? Math.Abs(domEdge3D.Dot(k.U)) * 0.25 : 0.0;
                double sc = d + horizAlign;
                if (sc > bestScore + 1e-9) { bestScore = sc; best = k; }
            }
            return best.O;
        }

        // 全剖：车床回转件沿水平旋转中心线直接切开露出台阶内孔；常规件优先通过三维孔映射锁定真正的台阶孔圆心。
        // 若 CreateView 失败则清理已建剖切平面/剖切线，避免在主视图残留孤立的 A-A 剖切线。
        static D.DrawingView Section(D.DrawingView main, List<ModelHole> holes, double[] range, ModelFacts facts, F.Application app){
            D.CuttingPlane cut = null;
            S.Line2d cutLine = null;
            try {
                var edges = DrawingViewRead.Edges(main);
                var box = DrawingPlan.Box(edges);
                double cutY;
                if (facts != null && facts.PartKind == DrawingPartKind.Lathe) {
                    cutY = (box[1] + box[3]) / 2.0;
                } else {
                    var circles = edges.Where(e => e.Kind == DwgKind.Circle).ToList();
                    var map = (holes != null && range != null) ? HoleMap(main, edges, holes, range) : new Dictionary<DwgEdge, ModelHole>();
                    var steppedCircles = circles.Where(c => {
                        ModelHole mh;
                        return map.TryGetValue(c, out mh) && mh != null && ModelFacts.IsStepped(mh);
                    }).ToList();
                    var pool = steppedCircles.Count > 0 ? steppedCircles : circles;
                    DwgEdge best = null; int bestN = 0;
                    foreach (var c in pool) {
                        int n = circles.Count(d => Math.Abs(d.Cx - c.Cx) < 1e-5 && Math.Abs(d.Cy - c.Cy) < 1e-5);
                        if (n > bestN || (n == bestN && best != null && c.R > best.R)) { bestN = n; best = c; }
                    }
                    if (best == null || (steppedCircles.Count == 0 && bestN < 2)) return null;
                    cutY = best.Cy;
                }
                var a = DwgWriter.ToSheet(main, box[0], cutY); var b = DwgWriter.ToSheet(main, box[2], cutY);
                cut = main.CuttingPlanes.Add();
                // 剖切线两端出头收紧到 3.5mm，避免左侧箭头 A 压到主视图左侧的竖直坐标尺寸基线（7.5mm）
                cutLine = cut.Profile.Lines2d.AddBy2Points(a[0] - 0.0035, a[1], b[0] + 0.0035, b[1]);
                var sec = cut.CreateView();
                if (sec == null) {
                    CleanupCuttingPlane(cut, cutLine);
                    return null;
                }
                Idle(app); try { sec.Update(); } catch { } Idle(app);
                // 若零件在垂直于水平剖切线方向存在单侧径向交叉孔（如 02-003 衬套块 -Y 侧 M4 紧定螺钉孔），确保剖视朝向含径向孔的那半侧以便直接标出该孔
                if (holes != null && holes.Count > 0 && (facts == null || facts.PartKind != DrawingPartKind.Lathe)) {
                    try {
                        double dx, dy, dz, ux, uy, uz; D.ViewOrientationConstants vk;
                        main.ViewOrientation(out dx, out dy, out dz, out ux, out uy, out uz, out vk);
                        var yMain = new V3(dx, dy, dz).Unit().Cross(new V3(ux, uy, uz).Unit());
                        bool hasCrossHoleY = holes.Any(h => h != null && Math.Abs(h.Axis.Dot(yMain)) > 0.99);
                        if (hasCrossHoleY && DrawingViewRead.Edges(sec).Count(ed => ed.Kind == DwgKind.Circle) == 0) {
                            bool flippedOk = false;
                            try {
                                var origSide = cut.ViewSide;
                                var altSide = origSide == F.SectionViewProfileSide.igLeftProfileSide
                                    ? F.SectionViewProfileSide.igRightProfileSide
                                    : F.SectionViewProfileSide.igLeftProfileSide;
                                cut.ViewSide = altSide;
                                Idle(app); try { sec.Update(); } catch { } Idle(app);
                                if (DrawingViewRead.Edges(sec).Count(ed => ed.Kind == DwgKind.Circle) > 0) {
                                    flippedOk = true;
                                } else {
                                    cut.ViewSide = origSide;
                                    Idle(app); try { sec.Update(); } catch { } Idle(app);
                                }
                            } catch { }
                            if (!flippedOk) {
                                try { sec.Delete(); } catch { }
                                CleanupCuttingPlane(cut, cutLine);
                                cut = main.CuttingPlanes.Add();
                                cutLine = cut.Profile.Lines2d.AddBy2Points(b[0] + 0.0035, b[1], a[0] - 0.0035, a[1]);
                                sec = cut.CreateView();
                                if (sec == null) {
                                    CleanupCuttingPlane(cut, cutLine);
                                    return null;
                                }
                                Idle(app); try { sec.Update(); } catch { } Idle(app);
                            }
                        }
                    } catch { }
                }
                return sec;
            } catch (Exception e) {
                CleanupCuttingPlane(cut, cutLine);
                Log.Write("DrawingSection", e);
                return null;
            }
        }

        static void CleanupCuttingPlane(D.CuttingPlane cut, S.Line2d cutLine){
            if (cut == null) return;
            try { ((dynamic)cut).Delete(); return; } catch { }
            try { cut.DisplayCaption = false; } catch { }
            if (cutLine != null) {
                try {
                    cut.Profile.BeginEdit();
                    try { cutLine.Delete(); } finally { cut.Profile.EndEdit(); }
                } catch {
                    try { cutLine.Delete(); } catch { }
                }
            }
        }

        static V3 Unit(int axis, int sign){ return new V3(axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0); }

        // 统计沿当前视图视线轴被实体完全遮挡的真实三维孔数量（仅检查隐藏圆且该圆心处无可见孔圆）：
        // 严格排除外凸台圆（如 1.5kw电机法兰-1 的 Ø110）与背面沉孔外口（如 02-031 的 Ø15 与可见 Ø9 同心），
        // 既避免误补冗余背面页，又避免把大板背面视图的 BlindOnly 错翻成重标全部通孔。
        static int CountOccludedModelHoles(D.DrawingView view, List<ModelHole> holes, double[] range, out int occludedThrough){
            occludedThrough = 0;
            if (view == null || holes == null || holes.Count == 0 || range == null) return 0;
            try {
                var hidCircles = DrawingViewRead.HiddenCircles(view);
                if (hidCircles.Count == 0) return 0;
                var visEdges = DrawingViewRead.Edges(view);
                var visCircles = visEdges.Where(e => e.Kind == DwgKind.Circle).ToList();
                // 只保留圆心处完全没有可见圆的隐藏圆（真正整孔被遮挡，而非背面沉孔口）
                var pureHid = hidCircles.Where(hc => !visCircles.Any(vc => Math.Abs(vc.Cx - hc.Cx) < 2e-4 && Math.Abs(vc.Cy - hc.Cy) < 2e-4)).ToList();
                if (pureHid.Count == 0) return 0;
                var allForFrame = new List<DwgEdge>(visEdges.Count + pureHid.Count);
                allForFrame.AddRange(visEdges);
                allForFrame.AddRange(pureHid);
                var map = HoleMap(view, allForFrame, holes, range);
                var matched = new HashSet<ModelHole>();
                foreach (var hc in pureHid) {
                    ModelHole mh;
                    if (map.TryGetValue(hc, out mh) && mh != null && matched.Add(mh)) {
                        if (mh.Through) occludedThrough++;
                    }
                }
                return matched.Count;
            } catch { return 0; }
        }

        static void SetViewScaleText(D.DrawingView v, double scale){
            if (v == null || scale <= 0) return;
            try { v.ScaleDefinitionText = DrawingPlan.ScaleText(scale); } catch { }
        }

        static bool ShouldSkipViewCenters(D.DrawingView v, ModelFacts facts, List<ModelHole> holes){
            if (v == null || facts == null) return false;
            if (DrawingStandardsRules.ShouldSuppressAutoCenterMarks(facts.ProcessCategory, false)) return true;
            if (facts.ProcessCategory == DrawingProcessCategory.AluminumProfileSingle && facts.ProfileExtrusionAxis >= 0) {
                var sight = SightAxis(v);
                if (DominantAxis(sight) == facts.ProfileExtrusionAxis) {
                    bool hasEndTap = holes != null && holes.Any(h => h != null
                        && Math.Abs(Math.Abs(h.Axis.Dot(sight)) - 1.0) < 1e-3
                        && h.Spec != null && h.Spec.Kind == HoleKind.Tapped);
                    return DrawingStandardsRules.ShouldSuppressAutoCenterMarks(facts.ProcessCategory, !hasEndTap);
                }
            }
            return false;
        }

        static void RetrieveCenters(D.DrawingView v, string centerStyle){
            if (v == null) return;
            try {
                object st = string.IsNullOrEmpty(centerStyle) ? (object)Type.Missing : centerStyle;
                // 显式开启圆孔中心标记（不含小圆角弧）与完整圆柱孔中心线，使用模板红色「中心线」样式
                ((dynamic)v).RetrieveCenterLinesCenterMarks(
                    true, st,
                    true, true, true, false,
                    true, false,
                    true, false, false, false,
                    false, false, 0.0, 0.0, 0.0, 0.0);
            } catch (Exception e) { Log.Write("DrawingCenterMarks", e); }
        }

        static double[] IsoContourSheetBox(D.DrawingView iso){
            if (iso == null) return new[] { 0.0, 0.0, 0.0, 0.0 };
            try {
                var es = DrawingViewRead.Edges(iso);
                if (es.Count > 0) {
                    var vb = DrawingPlan.Box(es);
                    var p0 = DwgWriter.ToSheet(iso, vb[0], vb[1]);
                    var p1 = DwgWriter.ToSheet(iso, vb[2], vb[3]);
                    return new[] { Math.Min(p0[0], p1[0]), Math.Min(p0[1], p1[1]), Math.Max(p0[0], p1[0]), Math.Max(p0[1], p1[1]) };
                }
            } catch { }
            return DwgWriter.SheetBox(iso);
        }

        // 把视图挪到中心 = (x,y)。折叠出来的视图只沿折叠方向挪（另一方向要和主视图对齐）
        static void Center(D.DrawingView v, double x, double y, bool moveX, bool moveY){
            try {
                double a, b, c, d; v.Range(out a, out b, out c, out d);
                double ox, oy; v.GetOrigin(out ox, out oy);
                double dx = moveX ? x - (a + c) / 2 : 0, dy = moveY ? y - (b + d) / 2 : 0;
                if (Math.Abs(dx) > 1e-6 || Math.Abs(dy) > 1e-6) v.SetOrigin(ox + dx, oy + dy);
            } catch (Exception e) { Log.Write("DrawingCenter", e); }
        }
    }
}
