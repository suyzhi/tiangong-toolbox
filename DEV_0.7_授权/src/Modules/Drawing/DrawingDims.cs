using System;
using System.Collections.Generic;
using System.Linq;
using D=SolidEdgeDraft;
using F=SolidEdgeFramework;
using S=SolidEdgeFrameworkSupport;

namespace TianGongCadSuite {
    // 一键出图：把 DrawingPlan 算好的尺寸写进天工。
    //
    // 两条实测出来的硬规矩（2026-11-03 DrawProbe2/3，天工 225.03）：
    //   1. 传给 Dimensions.AddXxx / Balloons.AddByTerminator 的 x,y 是**图纸坐标**（ViewToSheet 换过的）；
    //   2. 图元要先包成引用 view.GetReferenceToGraphicMember2[图元] 再传。直接传 DVLine2d / DVCircle2d：尺寸值对，
    //      但画在图纸左下角（拿视图坐标当图纸坐标用了）；圆弧直接传 AddRadius 一律 0x80040223，包成引用就好了。
    public sealed class DwgWriter {
        readonly D.Sheet sheet;
        readonly S.Dimensions dims;
        public int Created, Failed;
        public readonly List<string> Notes = new List<string>();
        public DwgSpace Space;   // 建好的尺寸占的地方登记进去，后面的引线文字避开
        public string StyleName = "";
        public bool UnbrokenTempMode;   // 断裂视图临时展开标注期间放宽 X 向纸边判定，恢复断裂后由 AuditBrokenSheetBounds 复核全图框
        readonly List<S.Dimension> tempLinearDims = new List<S.Dimension>(); // 断裂展开期间新建的线性/直径尺寸，恢复断裂后逐条复核边界（绝不误删坐标尺寸链）
        readonly List<double[]> calloutBoxes = new List<double[]>();   // 已放置的引线标注文字框（实测碰撞兜底防重叠）
        readonly List<double[]> hardBoxes = new List<double[]>();      // 坐标尺寸带 / 角度尺寸框等硬障碍（引线标注微调时同样严禁压入）

        public DwgWriter(D.Sheet s){ sheet = s; dims = (S.Dimensions)s.Dimensions; }
        public DwgWriter(D.Sheet s, D.DraftDocument doc, string styleName) : this(s){
            StyleName = styleName ?? "";
            if (!string.IsNullOrEmpty(StyleName)) ApplySheetStyle(doc, s, StyleName);
        }

        // 读取工程图文档里全部尺寸样式名称（供 DrawingStyleRules 择优）
        public static List<string> AvailableStyles(D.DraftDocument doc){
            var list = new List<string>();
            if (doc == null) return list;
            try {
                var styles = (S.DimensionStyles)doc.DimensionStyles;
                for (int i = 1; i <= styles.Count; i++) {
                    try { string n = styles.Item(i).Name; if (!string.IsNullOrEmpty(n)) list.Add(n); } catch { }
                }
            } catch (Exception e) { Log.Write("DrawingAvailableStyles", e); }
            return list;
        }

        // 按 1-based 索引查找指定名称的 DimensionStyle 对象（天工 225 上 styles.Item(string) 报 0x80040223，必须按索引遍历）
        public static S.DimensionStyle FindStyleObject(D.DraftDocument doc, string styleName){
            if (doc == null || string.IsNullOrEmpty(styleName)) return null;
            try {
                var styles = (S.DimensionStyles)doc.DimensionStyles;
                S.DimensionStyle ci = null;
                for (int i = 1; i <= styles.Count; i++) {
                    try {
                        var st = styles.Item(i);
                        string n = st.Name ?? "";
                        if (string.Equals(n, styleName, StringComparison.Ordinal)) return st;
                        if (ci == null && string.Equals(n, styleName, StringComparison.OrdinalIgnoreCase)) ci = st;
                    } catch { }
                }
                return ci;
            } catch (Exception e) {
                Log.Write("DrawingFindStyleObject", e);
                return null;
            }
        }

        // 读取工程图文档当前的活动尺寸样式名（缺失公司样式时用于检索中心线后恢复原活动样式）
        public static string GetActiveStyle(D.DraftDocument doc){
            if (doc == null) return "";
            try { return ((S.DimensionStyles)doc.DimensionStyles).Active ?? ""; }
            catch (Exception e) { Log.Write("DrawingGetActiveStyle", e); return ""; }
        }

        // 切换工程图文档的当前活动尺寸样式（新建尺寸 / 气泡 / 形位公差 / 粗糙度一律继承当前活动样式）
        public static bool SetActiveStyle(D.DraftDocument doc, string styleName){
            if (doc == null || string.IsNullOrEmpty(styleName)) return false;
            try {
                var styles = (S.DimensionStyles)doc.DimensionStyles;
                styles.Active = styleName;
                return true;
            } catch (Exception e) {
                Log.Write("DrawingSetActiveStyle", e);
                return false;
            }
        }

        // 双重锁定图纸级尺寸样式：同时设文档活动样式 + 4 类标注集合（Dimensions/Balloons/FCF/SurfaceFinish）的 Style 对象，
        // 避免天工在交互界面、样式映射或视图操作下回退到模板保存时的默认样式（A3-孔 / A4-水平2 / ISO）。
        public static bool ApplySheetStyle(D.DraftDocument doc, D.Sheet sheet, string styleName){
            if (doc == null || string.IsNullOrEmpty(styleName)) return false;
            bool ok = SetActiveStyle(doc, styleName);
            var st = FindStyleObject(doc, styleName);
            if (sheet != null && st != null) {
                try { ((S.Dimensions)sheet.Dimensions).Style = st; ok = true; } catch (Exception e) { Log.Write("DrawingDimsStyle", e); }
                try { ((S.Balloons)sheet.Balloons).Style = st; } catch { }
                try { ((S.FeatureControlFrames)sheet.FeatureControlFrames).Style = st; } catch { }
                try { ((S.SurfaceFinishSymbols)sheet.SurfaceFinishSymbols).Style = st; } catch { }
            }
            return ok;
        }

        public static void ClearCollectionStyles(D.Sheet sheet){
            if (sheet == null) return;
            try { ((S.Dimensions)sheet.Dimensions).ClearStyle(); } catch { }
            try { ((S.Balloons)sheet.Balloons).ClearStyle(); } catch { }
            try { ((S.FeatureControlFrames)sheet.FeatureControlFrames).ClearStyle(); } catch { }
            try { ((S.SurfaceFinishSymbols)sheet.SurfaceFinishSymbols).ClearStyle(); } catch { }
        }

        // 逐个新建对象兜底核验：紧跟在 AddXxx 之后、修改前后缀/公差/折线之前调用；若样式不是目标样式则强制写回 Style.Name。
        public static void EnsureStyle(S.Dimension d, string styleName){
            if (d == null || string.IsNullOrEmpty(styleName)) return;
            try {
                var st = d.Style;
                if (st != null && !string.Equals(st.Name, styleName, StringComparison.Ordinal)) st.Name = styleName;
            } catch (Exception e) { Log.Write("DrawingEnsureDimStyle", e); }
        }
        public static void EnsureStyle(S.Balloon b, string styleName){
            if (b == null || string.IsNullOrEmpty(styleName)) return;
            try {
                var st = b.Style;
                if (st != null && !string.Equals(st.Name, styleName, StringComparison.Ordinal)) st.Name = styleName;
            } catch (Exception e) { Log.Write("DrawingEnsureBalloonStyle", e); }
        }
        public static void EnsureStyle(S.FeatureControlFrame f, string styleName){
            if (f == null || string.IsNullOrEmpty(styleName)) return;
            try {
                var st = f.Style;
                if (st != null && !string.Equals(st.Name, styleName, StringComparison.Ordinal)) st.Name = styleName;
            } catch (Exception e) { Log.Write("DrawingEnsureFcfStyle", e); }
        }
        public static void EnsureStyle(S.SurfaceFinishSymbol s, string styleName){
            if (s == null || string.IsNullOrEmpty(styleName)) return;
            try {
                var st = s.Style;
                if (st != null && !string.Equals(st.Name, styleName, StringComparison.Ordinal)) st.Name = styleName;
            } catch (Exception e) { Log.Write("DrawingEnsureSfsStyle", e); }
        }

        public static object Ref(D.DrawingView v, object member){
            try { return v.GetReferenceToGraphicMember2[member]; } catch { }
            F.Reference r; v.GetReferenceToGraphicMember(member, out r); return r;
        }
        public static double[] ToSheet(D.DrawingView v, double x, double y){ double a, b; v.ViewToSheet(x, y, out a, out b); return new[] { a, b }; }
        public static double[] SheetBox(D.DrawingView v){ double a, b, c, d; v.Range(out a, out b, out c, out d); return new[] { a, b, c, d }; }
        static double[] ContourSheetBox(D.DrawingView v, double[] contourBox){
            if (contourBox != null && contourBox.Length >= 4 && contourBox[2] > contourBox[0] && contourBox[3] > contourBox[1]) {
                var p0 = ToSheet(v, contourBox[0], contourBox[1]);
                var p1 = ToSheet(v, contourBox[2], contourBox[3]);
                return new[] { Math.Min(p0[0], p1[0]), Math.Min(p0[1], p1[1]), Math.Max(p0[0], p1[0]), Math.Max(p0[1], p1[1]) };
            }
            return SheetBox(v);
        }
        void Occupy(object o){ if (Space == null || o == null) return; try { double a, b, c, d; ((dynamic)o).Range(out a, out b, out c, out d); Space.Add(a, b, c, d); } catch { } }

        // 一串坐标尺寸。run 的坐标都是视图坐标；文字线、文字位置换成图纸坐标再交给天工。
        // 只有 2 个落点（例如板厚 1 / 4 / 20）时改用干净的线性尺寸（并按跨度自动翻转端符），避免「0」「1」叠成蓝块。
        public int Ordinate(D.DrawingView v, OrdinateRun run, double scale){
            return Ordinate(v, run, scale, null);
        }
        public int Ordinate(D.DrawingView v, OrdinateRun run, double scale, double[] contourBox){
            if (run == null) return 0;
            var cbox = ContourSheetBox(v, contourBox);
            if (DrawingStyleRules.ShouldUseLinearSpan(run) && LinearSpan(v, run, scale, cbox)) return 2;

            S.Dimension origin;
            var o = run.Origin;
            var op = ToSheet(v, o.X, o.Y);
            // 文字线：Horizontal 时是一条水平线（y = run.Line），文字竖排；否则是竖线（x = run.Line）
            Func<double, double[]> textAt = c => run.Horizontal ? ToSheet(v, c, run.Line) : ToSheet(v, run.Line, c);
            double uX0 = double.MaxValue, uY0 = double.MaxValue, uX1 = double.MinValue, uY1 = double.MinValue;
            Action<S.Dimension> trackBounds = dim => {
                if (dim == null) return;
                try {
                    double a, b, c, e; dim.Range(out a, out b, out c, out e);
                    if (c > a + 1e-6 || e > b + 1e-6) {
                        if (a < uX0) uX0 = a; if (b < uY0) uY0 = b;
                        if (c > uX1) uX1 = c; if (e > uY1) uY1 = e;
                    }
                    int kc = dim.KeyPointCount;
                    int idx = kc > 5 ? 5 : (kc >= 3 ? 2 : kc - 1);
                    if (idx >= 0) {
                        double tx, ty, kz; F.KeyPointType kt; int hh;
                        dim.GetKeyPoint(idx, out tx, out ty, out kz, out kt, out hh);
                        if (Math.Abs(tx) > 1e-9 || Math.Abs(ty) > 1e-9) {
                            if (tx - 0.003 < uX0) uX0 = tx - 0.003; if (tx + 0.003 > uX1) uX1 = tx + 0.003;
                            if (ty - 0.003 < uY0) uY0 = ty - 0.003; if (ty + 0.003 > uY1) uY1 = ty + 0.003;
                        }
                    }
                } catch { }
            };
            try {
                // 基准固定落在自身真实坐标上（AddCoordinateOriginEx 无法被折走）
                var tp = textAt(o.Coord);
                origin = dims.AddCoordinateOriginEx(Ref(v, o.Edge.Tag), op[0], op[1], 0, o.KeyPoint, tp[0], tp[1], 0);
                EnsureStyle(origin, StyleName);
                try { if (Math.Abs(origin.TrackDistance) > 1e-6) origin.TrackDistance = 0; } catch { }
                Created++; Occupy(origin); RecordCoordText(origin); trackBounds(origin);
            } catch (Exception e) { Failed++; Notes.Add("坐标尺寸基准建不出来：" + e.Message); return 0; }
            int n = 1;
            // 按到基准的距离由近及远依次添加，交给天工原生坐标串自动避让折线（2026-11-23 DrawJogProbe 实测：
            // 天工 AddCoordinateEx 已按字高自动做 3.49/3.81mm 等距无重叠折线；此前手工调用 SetJogPoint2 会把
            // 已自动折线的末尾尺寸甩飞 -205mm 触发 flung 复位 Jogged=false，反把 290/300、16/21、12/15 砸在一起）。
            foreach (var t in run.Targets.OrderBy(x => Math.Abs(x.Coord - o.Coord))) {
                try {
                    var p = ToSheet(v, t.X, t.Y);
                    var tp = textAt(t.Coord);
                    var d = dims.AddCoordinateEx(origin, Ref(v, t.Edge.Tag), p[0], p[1], 0, t.KeyPoint, tp[0], tp[1], 0);
                    EnsureStyle(d, StyleName);
                    // 落点在零件深处时天工新建的坐标尺寸会带负的 TrackDistance，归零即与基准齐平
                    try { if (Math.Abs(d.TrackDistance) > 1e-6) d.TrackDistance = 0; } catch { }
                    Created++; n++; Occupy(d); RecordCoordText(d); trackBounds(d);
                } catch (Exception e) { Failed++; Log.Write("DrawingOrdinate", e); }
            }
            // 将整条坐标串位于视图轮廓外侧的文字带合并登记为连续整体禁区（防止倒角/孔引线钻进 1342/1392/1422/1482 数字间隙）
            if (!UnbrokenTempMode && uX1 > uX0 + 1e-4 && uY1 > uY0 + 1e-4 && cbox != null && cbox.Length >= 4) {
                double[] band = null;
                if (run.Horizontal) {
                    if (run.LowSide) {
                        double by1 = Math.Min(uY1, cbox[1] - 0.001);
                        double by0 = Math.Min(uY0, cbox[1] - 0.015);
                        if (by1 > by0 + 0.002) band = new[] { uX0 - 0.0025, by0 - 0.0015, uX1 + 0.0025, by1 + 0.001 };
                    } else {
                        double by0 = Math.Max(uY0, cbox[3] + 0.001);
                        double by1 = Math.Max(uY1, cbox[3] + 0.015);
                        if (by1 > by0 + 0.002) band = new[] { uX0 - 0.0025, by0 - 0.001, uX1 + 0.0025, by1 + 0.0015 };
                    }
                } else {
                    if (run.LowSide) {
                        double bx1 = Math.Min(uX1, cbox[0] - 0.001);
                        double bx0 = Math.Min(uX0, cbox[0] - 0.015);
                        if (bx1 > bx0 + 0.002) band = new[] { bx0 - 0.0015, uY0 - 0.0025, bx1 + 0.001, uY1 + 0.0025 };
                    } else {
                        double bx0 = Math.Max(uX0, cbox[2] + 0.001);
                        double bx1 = Math.Max(uX1, cbox[2] + 0.015);
                        if (bx1 > bx0 + 0.002) band = new[] { bx0 - 0.001, uY0 - 0.0025, bx1 + 0.0015, uY1 + 0.0025 };
                    }
                }
                if (band != null) {
                    if (Space != null) Space.Add(band);
                    hardBoxes.Add(band);
                }
            }
            return n;
        }

        // 把坐标尺寸文字/基准圈区域登记进 DwgSpace.dimTexts，使后续孔/圆弧引线自动绕开「0」圈和坐标数字
        void RecordCoordText(S.Dimension d){
            if (Space == null || d == null) return;
            try {
                int kc = d.KeyPointCount;
                int idx = kc > 5 ? 5 : (kc >= 3 ? 2 : kc - 1);
                if (idx < 0) return;
                double tx, ty, kz; F.KeyPointType kt; int hh;
                d.GetKeyPoint(idx, out tx, out ty, out kz, out kt, out hh);
                if (Math.Abs(tx) < 1e-9 && Math.Abs(ty) < 1e-9) return;
                Space.AddDimText(new[] { tx - 0.0028, ty - 0.0028, tx + 0.0028, ty + 0.0028 });
            } catch { }
        }

        // 2 落点单跨度（板厚、单台阶、侧视总宽）用线性尺寸代替 2 点坐标串，摆在 run 指定的 LowSide 一侧。
        // 窄跨度自动翻转端符（外箭头朝里指 -->|<--），极窄跨度将数字引到箭头外侧防止压线。
        bool LinearSpan(D.DrawingView v, OrdinateRun run, double scale, double[] cbox){
            var a = run.Origin;
            var b = run.Targets[0];
            S.Dimension d = null;
            try {
                var pa = ToSheet(v, a.X, a.Y);
                var pb = ToSheet(v, b.X, b.Y);
                d = dims.AddDistanceBetweenObjects(
                    Ref(v, a.Edge.Tag), pa[0], pa[1], 0, a.KeyPoint,
                    Ref(v, b.Edge.Tag), pb[0], pb[1], 0, b.KeyPoint);
                EnsureStyle(d, StyleName);
                double expected = Math.Abs(b.Coord - a.Coord);
                if (!TryAlignLinearMeasurement(d, run.Horizontal, expected, !a.KeyPoint && !b.KeyPoint)) {
                    try { d.Delete(); } catch { }
                    return false;
                }
                var linePt = run.Horizontal ? ToSheet(v, (a.X + b.X) / 2, run.Line) : ToSheet(v, run.Line, (a.Y + b.Y) / 2);
                double targetCoord = run.Horizontal ? linePt[1] : linePt[0];
                double want;
                if (run.Horizontal) want = run.LowSide ? Math.Min(pa[1], pb[1]) - targetCoord : targetCoord - Math.Max(pa[1], pb[1]);
                else want = run.LowSide ? Math.Min(pa[0], pb[0]) - targetCoord : targetCoord - Math.Max(pa[0], pb[0]);
                if (want < 0.005) want = 0.0075;
                PlaceLinearOutside(d, want, cbox, targetCoord, run.Horizontal, run.LowSide);
                ApplyLinearTerminator(d, scale, cbox, run.Horizontal, false);
                if (UnbrokenTempMode) tempLinearDims.Add(d);
                Created++; Occupy(d);
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingLinearSpan", e);
                return false;
            }
        }

        // 线性尺寸端符优化：窄跨度翻转端符让两个箭头从外朝里指（-->| 4 |<--），极窄跨度顺带把数字移到单侧箭头外；
        // 竖直尺寸若位于俯视图左侧（紧邻上方主视图），优先向下侧引出数字，避免文字向上冲入主视图轮廓或延伸线。
        static void ApplyLinearTerminator(S.Dimension d, double scale, double[] cbox = null, bool horizontal = true, bool preferBreakLow = false){
            if (d == null) return;
            try {
                string valText = Math.Round(d.Value * 1000.0, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                if (DrawingStyleRules.ShouldFlipLinearTerminator(d.Value, scale, valText)) {
                    d.TerminatorPosition = true;
                    if (DrawingStyleRules.ShouldBreakNarrowLinearText(d.Value, scale, valText)) {
                        try {
                            double bDist = DrawingStyleRules.NarrowLinearBreakDistance(valText);
                            var firstSide = preferBreakLow
                                ? S.DimBreakPositionConstants.igDimBreakLeft
                                : S.DimBreakPositionConstants.igDimBreakRight;
                            var altSide = preferBreakLow
                                ? S.DimBreakPositionConstants.igDimBreakRight
                                : S.DimBreakPositionConstants.igDimBreakLeft;
                            d.BreakPosition = firstSide;
                            d.BreakDistance = bDist;
                            if (!horizontal && cbox != null && cbox.Length >= 4) {
                                double x0, y0, x1, y1;
                                d.Range(out x0, out y0, out x1, out y1);
                                if ((preferBreakLow && y1 > cbox[3] + 0.004) || (!preferBreakLow && y0 < 0.044)) {
                                    d.BreakPosition = altSide;
                                    d.BreakDistance = bDist;
                                }
                            }
                        } catch { }
                    }
                }
            } catch (Exception e) { Log.Write("DrawingLinearTerminator", e); }
        }

        static double LinearSideError(double x0, double y0, double x1, double y1, double[] cbox, double targetCoord, bool horizontal, bool lowSide){
            // 只校验尺寸线所在外延端（忽略拉回零件内部的延伸线另一端，否则合法外置尺寸的中心 cx/cy 会被误罚导致缩回零件内）
            double pen = 0;
            if (horizontal) {
                if (lowSide) {
                    if (y0 >= cbox[1] - 0.0020) pen += 1.0;
                    return pen + Math.Abs(y0 - targetCoord);
                }
                if (y1 <= cbox[3] + 0.0020) pen += 1.0;
                return pen + Math.Abs(y1 - targetCoord);
            }
            if (lowSide) {
                if (x0 >= cbox[0] - 0.0020) pen += 1.0;
                return pen + Math.Abs(x0 - targetCoord);
            }
            if (x1 <= cbox[2] + 0.0020) pen += 1.0;
            return pen + Math.Abs(x1 - targetCoord);
        }

        // 对齐线性尺寸测量方向：当测量两条平行直线边（preferImplied=true）时优先采用 igDimAxisModeImplied，
        // 避免天工 225 在 igDimAxisModeDefault 水平尺寸上出现 COM Range 与 PDF 渲染器 TrackDistance Y 符号反向的问题。
        static bool TryAlignLinearMeasurement(S.Dimension d, bool horizontal, double expected, bool preferImplied = false){
            if (d == null) return false;
            var pri = horizontal ? S.DimensionOrientationConstants.igOrientationHorizontal : S.DimensionOrientationConstants.igOrientationVertical;
            var alt = horizontal ? S.DimensionOrientationConstants.igOrientationVertical : S.DimensionOrientationConstants.igOrientationHorizontal;
            double tol = expected > 1e-6 ? Math.Max(1.5e-4, expected * 0.02) : 1.5e-4;
            if (preferImplied && expected > 1e-6) {
                try { d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeImplied; d.MeasurementAxisDirection = true; } catch { }
                if (Math.Abs(d.Value - expected) <= tol) return true;
                try { d.MeasurementAxisDirection = false; } catch { }
                if (Math.Abs(d.Value - expected) <= tol) return true;
                try { d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeDefault; } catch { }
            }
            try { d.SetOrientation(pri); } catch { }
            if (expected <= 1e-6) return true;
            if (Math.Abs(d.Value - expected) <= tol) return true;
            if (!preferImplied) {
                try { d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeImplied; d.MeasurementAxisDirection = true; } catch { }
                if (Math.Abs(d.Value - expected) <= tol) return true;
                try { d.MeasurementAxisDirection = false; } catch { }
                if (Math.Abs(d.Value - expected) <= tol) return true;
            }
            try { d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeDefault; d.SetOrientation(alt); } catch { }
            if (Math.Abs(d.Value - expected) <= tol) return true;
            try { d.SetOrientation(pri); } catch { }
            return Math.Abs(d.Value - expected) <= tol;
        }

        // 闭环校准线性/直径尺寸的 TrackDistance，确保尺寸线与数字严格落在视图轮廓外侧 targetCoord 处且严守图框边界：
        // 限制最大 TrackDistance 并对越出图框或垂直/水平方向异常飘飞的尺寸施加重罚，彻底杜绝尺寸线冲出 A3/A4 图框。
        void PlaceLinearOutside(S.Dimension d, double want, double[] cbox, double targetCoord, bool horizontal, bool lowSide, double maxTrackLimit = 0.048){
            if (d == null) return;
            double sw = Space != null ? Space.SheetW : 0.420;
            double sh = Space != null ? Space.SheetH : 0.297;
            double viewH = Math.Max(0.010, cbox[3] - cbox[1]);
            double viewW = Math.Max(0.010, cbox[2] - cbox[0]);
            double span = horizontal ? (cbox[3] - cbox[1]) : (cbox[2] - cbox[0]);
            double trackCap = Math.Max(Math.Max(0.048, maxTrackLimit), span + 0.028);
            Func<double, double> evalTrack = tr => {
                d.TrackDistance = tr;
                double x0, y0, x1, y1; d.Range(out x0, out y0, out x1, out y1);
                double err = LinearSideError(x0, y0, x1, y1, cbox, targetCoord, horizontal, lowSide);
                // 严禁尺寸范围越出图纸边界或冲进底栏标题栏（断裂视图临时展开标注时仅放宽 X 边界，Y 边界与高度爆炸仍严守）
                bool oobY = y0 < 0.044 || y1 > sh - 0.006;
                bool oobX = !UnbrokenTempMode && (x0 < 0.006 || x1 > sw - 0.006);
                if (oobX || oobY) err += 100.0;
                // 防止垂直直径/水平长度尺寸在旋转/断裂视图上发生垂直方向异常飘飞（如传动轴01 y1 冲到 333mm）
                if (!horizontal && (y1 - y0) > viewH + 0.042) err += 50.0 + (y1 - y0);
                if (horizontal && (x1 - x0) > viewW + 0.042) err += 50.0 + (x1 - x0);
                try {
                    int kc = d.KeyPointCount;
                    if (kc > 0) {
                        double tx, ty, tz; F.KeyPointType kt; int hh;
                        d.GetKeyPoint(kc - 1, out tx, out ty, out tz, out kt, out hh);
                        if (Math.Abs(tx) > 1e-6 || Math.Abs(ty) > 1e-6) {
                            if (DrawingStyleRules.IsTextInsideView(tx, ty, cbox, horizontal, lowSide, 0.0015)) err += 12.0;
                            double textCoord = horizontal ? ty : tx;
                            err += Math.Abs(textCoord - targetCoord) * 0.65;
                        }
                    }
                } catch { }
                return err;
            };
            Func<double> readActual = () => {
                try {
                    int kc = d.KeyPointCount;
                    if (kc > 0) {
                        double tx, ty, tz; F.KeyPointType kt; int hh;
                        d.GetKeyPoint(kc - 1, out tx, out ty, out tz, out kt, out hh);
                        if (Math.Abs(tx) > 1e-6 || Math.Abs(ty) > 1e-6) return horizontal ? ty : tx;
                    }
                } catch { }
                double x0, y0, x1, y1; d.Range(out x0, out y0, out x1, out y1);
                return horizontal ? (lowSide ? y0 : y1) : (lowSide ? x0 : x1);
            };
            double clampedWant = Math.Min(trackCap, Math.Max(0.005, want));
            double halfSpan = Math.Min(trackCap * 0.70, span * 0.55);
            double fullSpan = Math.Min(trackCap, span + 0.012);
            double bestTrack = clampedWant, bestErr = double.MaxValue;
            foreach (double tr in new[] { clampedWant, -clampedWant, clampedWant + halfSpan, -(clampedWant + halfSpan), clampedWant + fullSpan, -(clampedWant + fullSpan) }) {
                try {
                    double err = evalTrack(tr);
                    if (err < bestErr) { bestErr = err; bestTrack = tr; }
                    if (err < 0.0025) break;
                } catch { }
            }
            if (bestErr > 0.0025 && bestErr < 40.0) {
                try {
                    d.TrackDistance = bestTrack;
                    double c1 = readActual();
                    double probe = bestTrack + (bestTrack >= 0 ? 0.008 : -0.008);
                    d.TrackDistance = probe;
                    double c2 = readActual();
                    double slope = (c2 - c1) / (probe - bestTrack);
                    if (Math.Abs(slope) > 0.2) {
                        double exact = bestTrack + (targetCoord - c1) / slope;
                        if (Math.Abs(exact) <= trackCap + 0.006) {
                            foreach (double cand in new[] { exact, exact + (lowSide ? -0.003 : 0.003) / slope }) {
                                if (Math.Abs(cand) > trackCap + 0.006) continue;
                                double err = evalTrack(cand);
                                if (err < bestErr) { bestErr = err; bestTrack = cand; }
                            }
                        }
                    }
                } catch { }
            }
            try { d.TrackDistance = bestTrack; } catch { }
            try { double fx0, fy0, fx1, fy1; d.Range(out fx0, out fy0, out fx1, out fy1); } catch { }
        }

        // 校验新建尺寸是否合法落在图框内部（未冲出纸张边界、未发生异常跨页飞线）
        bool IsDimensionWithinSheet(S.Dimension d, double[] cbox, bool horizontal){
            if (d == null) return false;
            try {
                double sw = Space != null ? Space.SheetW : 0.420;
                double sh = Space != null ? Space.SheetH : 0.297;
                double x0, y0, x1, y1; d.Range(out x0, out y0, out x1, out y1);
                if (y0 < 0.040 || y1 > sh - 0.005) return false;
                if (!UnbrokenTempMode && (x0 < 0.005 || x1 > sw - 0.005)) return false;
                if (cbox != null && cbox.Length >= 4) {
                    if (!horizontal && (y1 - y0) > Math.Max(0.055, (cbox[3] - cbox[1]) * 2.2 + 0.025)) return false;
                    if (horizontal && (x1 - x0) > Math.Max(0.065, (cbox[2] - cbox[0]) * 1.6 + 0.030)) return false;
                }
                return true;
            } catch { return true; }
        }

        // 孔：引线式直径，文字按 DrawingText.Hole 拼好的四段写（"4×" + 值/螺纹 + 贯通/深度 + 沉孔）。
        // 统一翻转 TerminatorPosition=true 让两端箭头均落于圆外朝圆心指（-->○<--），杜绝小孔箭头缩在孔内从内朝外挤成一团。
        public bool HoleCallout(D.DrawingView v, HoleGroup g, string prefix, string valueOverride, string suffix, string subfix, double[] textPos){
            var c = g.Leader;
            S.Dimension d = null;
            try { d = dims.AddRadialDiameter(Ref(v, c.Tag)); }
            catch { try { d = dims.AddCircularDiameter(Ref(v, c.Tag)); } catch (Exception e) { Failed++; Notes.Add("孔 Ø" + g.DiameterMm + " 标不上：" + e.Message); return false; } }
            EnsureStyle(d, StyleName);
            Created++;
            // 螺纹孔不显示底孔直径：规格写进前缀（「4×M5」），尺寸值设成不显示（OverrideString 在天工里显示不出来，e2e-4 的 017）
            if (valueOverride.Length > 0) {
                try { d.PrefixString = prefix + valueOverride; } catch { }
                try { d.DisplayType = S.DimDispTypeConstants.igDimDisplayTypeBlank; } catch { }
            } else { try { if (prefix.Length > 0) d.PrefixString = prefix; } catch { } }
            try { if (suffix.Length > 0) d.SuffixString = suffix; } catch { }
            try { if (subfix.Length > 0) d.SubfixString = subfix; } catch { }
            var hs = ToSheet(v, c.Cx, c.Cy);
            PlaceAndGuardCallout(d, textPos, () => {
                try { d.TerminatorPosition = true; } catch { }
                // 实测（02-023 D33 / 02-029 D8）：引线往下拉时天工偶尔会把 LeaderDistance 塌缩成 0（水平横线消失、文字回缩压线）；
                // 检测到塌缩时强制恢复 ±4.5mm 水平引线肩部，保持干净的水平下划线引出。
                try {
                    if (Math.Abs(d.LeaderDistance) < 0.001) {
                        double sign = (textPos != null && textPos[0] < hs[0] - 0.0005) ? -1.0 : 1.0;
                        d.LeaderDistance = sign * 0.0045;
                    }
                } catch { }
            });
            LastCallout = d;
            return true;
        }
        public S.Dimension LastCallout;   // 刚建的孔标注（加公差、位置度框用）

        // ---- 公差（0.11.1 / Wave 4，规矩见 DrawingTolerance 与 DrawingStandardsRules）----
        // 确保极限配合偏差按 3 位小数显示（防止自定义模板默认 1~2 位小数把 +0.012 / -0.025 截断成 +0.0）
        static void EnforceTolDecimal3(S.Dimension d){
            if (d == null) return;
            try {
                var st = d.Style;
                if (st != null) st.PrimaryLinearToleranceDecimalRoundOff = S.DimDecimalRoundOffTypeConstants.igDimStyleDecimal_3;
            } catch { }
        }

        // 孔标注加公差带（默认 H7，大跨距/非金属放宽支持 H8 等），显示成「Ø6 H7(+0.012/0)」。
        // 和人图里的 H7 尺寸属性一模一样的设法（探针 7c）：
        // 标准配合 = true + 孔公差带 + 公差符号 + 显示类型 ClassPlusMinus，上下偏差天工自己按标准算。
        // 少了 PrimaryToleranceSymbol 图上只有 Ø6.6、偏差读不出（探针 7）。万一标准表算不出，按 ISO 286 查表兜底 3 位小数。
        public bool Fit(S.Dimension d, double diameterMm){
            return Fit(d, DrawingTolerance.PinFit, diameterMm);
        }
        public bool Fit(S.Dimension d, string fitClass, double diameterMm){
            if (d == null || string.IsNullOrEmpty(fitClass)) return false;
            try {
                bool isHole = char.IsUpper(fitClass[0]);
                d.UseStandardLimitAndFitTolerance = true;
                if (isHole) d.HoleClassString = fitClass; else d.ShaftClassString = fitClass;
                d.PrimaryToleranceSymbol = fitClass;
                d.DisplayType = S.DimDispTypeConstants.igDimDisplayTypeClassPlusMinus;
                EnforceTolDecimal3(d);
                string up = ""; try { up = d.PrimaryUpperTolerance ?? ""; } catch { }
                if (up.Length == 0) {
                    double u, l;
                    if (DrawingTolerance.Iso286Deviation(fitClass, diameterMm, out u, out l)) {
                        d.UseStandardLimitAndFitTolerance = false;
                        d.PrimaryUpperTolerance = DrawingTolerance.FormatLimitDeviation3(u);
                        d.PrimaryLowerTolerance = DrawingTolerance.FormatLimitDeviation3(l);
                    }
                }
                try { d.TerminatorPosition = true; } catch { }
                RecordCalloutShelf(d);
                return true;
            } catch (Exception e) { Notes.Add("Ø" + diameterMm + " 的 " + fitClass + " 没设上：" + e.Message); return false; }
        }

        // 位置度框：不带引线，紧贴在孔标注文字正下方居中（人图就这么放，普查 76% 的 H7 孔都有）。
        // 实测（DrawApiProbe2）：AddRadialDiameter 的 KP[3] 是文字中心、KP[4] 是横线最外端，以前拿 KP[4] 对齐会把框甩到文字最右端撞轴测图。
        public bool Position(S.Dimension d){
            return Position(d, DrawingTolerance.PositionFrame, null);
        }
        public bool Position(S.Dimension d, string frameCode){
            return Position(d, frameCode, null);
        }
        public bool Position(S.Dimension d, string frameCode, double[] placedBox){
            if (d == null) return false;
            try {
                int kc = d.KeyPointCount;
                double cx, cy;
                if (kc >= 5) {
                    double k3x, k3y, k4x, k4y, kz; F.KeyPointType kt; int hh;
                    d.GetKeyPoint(3, out k3x, out k3y, out kz, out kt, out hh);
                    d.GetKeyPoint(4, out k4x, out k4y, out kz, out kt, out hh);
                    cx = k3x; cy = Math.Min(k3y, k4y) - 0.0036;
                } else {
                    double kx, ky, kz; F.KeyPointType kt; int hh; d.GetKeyPoint(kc - 1, out kx, out ky, out kz, out kt, out hh);
                    double a, b, c, e; d.Range(out a, out b, out c, out e);
                    cx = (a + c) / 2; cy = ky - 0.0040;
                }
                // 防护：向下引出的孔标注在写入 H7 公差带后 KP[3]/KP[4] 偶发回跳至视图内部（如 02-007 16×Ø6 H7），
                // 校验其必须紧贴 placedBox 下沿，偏离超 12mm 时直接对齐 placedBox 正下方居中。
                if (placedBox != null && placedBox.Length >= 4) {
                    if (Math.Abs(cy - placedBox[1]) > 0.012 || cx < placedBox[0] - 0.015 || cx > placedBox[2] + 0.015) {
                        cx = (placedBox[0] + placedBox[2]) * 0.5;
                        cy = placedBox[1] + 0.0028;
                    }
                }
                const double fw = 0.016, fh = 0.0045;
                var f = ((S.FeatureControlFrames)sheet.FeatureControlFrames).Add(cx, cy, 0);
                EnsureStyle(f, StyleName);
                f.PrimaryFrame = string.IsNullOrEmpty(frameCode) ? DrawingTolerance.PositionFrame : frameCode;
                Created++;
                var fb = new[] { cx - fw / 2, cy - fh / 2, cx + fw / 2, cy + fh / 2 };
                if (Space != null) Space.Add(fb[0] - 0.001, fb[1] - 0.001, fb[2] + 0.001, fb[3] + 0.001);
                calloutBoxes.Add(fb);
                Occupy(f);
                return true;
            } catch (Exception ex) { Failed++; Notes.Add("位置度框没加上：" + ex.Message); return false; }
        }

        // 粗糙度：挂在视图里那条面的线上（at = 视图坐标），写 Ra 值；若挂在视图外轮廓边上却朝实体内部倒扣，自动翻转至轮廓外侧空气侧（符合 GB/T 131 从材料外指向表面）。
        public bool Roughness(D.DrawingView v, DwgEdge face, double[] at, string ra, double[] viewCbox = null){
            try {
                var p = ToSheet(v, at[0], at[1]);
                var s = ((S.SurfaceFinishSymbols)sheet.SurfaceFinishSymbols).AddByTerminator(Ref(v, face.Tag), p[0], p[1], 0, false);
                EnsureStyle(s, StyleName);
                try { s.SurfaceFinishSymbol = S.DimSurfTextureSymTypeConstants.igDimSurfaceFinishMachined; } catch { }
                s.RoughnessValue = ra;
                if (viewCbox != null && viewCbox.Length >= 4 && face != null) {
                    EnsureRoughnessOutsideOutline(s, face, p, viewCbox);
                }
                Created++; Occupy(s);
                return true;
            } catch (Exception ex) { Failed++; Notes.Add("粗糙度 Ra" + ra + " 没挂上：" + ex.Message); return false; }
        }

        static void EnsureRoughnessOutsideOutline(S.SurfaceFinishSymbol s, DwgEdge face, double[] p, double[] cbox){
            if (s == null || p == null || cbox == null || cbox.Length < 4) return;
            try {
                const double edgeNear = 0.0025;
                double outDx = 0, outDy = 0;
                if (face.IsVertical) {
                    if (Math.Abs(p[0] - cbox[2]) <= edgeNear && cbox[2] - cbox[0] > 0.005) outDx = 1.0;
                    else if (Math.Abs(p[0] - cbox[0]) <= edgeNear && cbox[2] - cbox[0] > 0.005) outDx = -1.0;
                } else if (face.IsHorizontal) {
                    if (Math.Abs(p[1] - cbox[3]) <= edgeNear && cbox[3] - cbox[1] > 0.005) outDy = 1.0;
                    else if (Math.Abs(p[1] - cbox[1]) <= edgeNear && cbox[3] - cbox[1] > 0.005) outDy = -1.0;
                }
                if (Math.Abs(outDx) < 0.5 && Math.Abs(outDy) < 0.5) return;

                Func<bool> isInside = () => {
                    double sx0, sy0, sx1, sy1;
                    s.Range(out sx0, out sy0, out sx1, out sy1);
                    double scx = (sx0 + sx1) * 0.5, scy = (sy0 + sy1) * 0.5;
                    return (scx - p[0]) * outDx + (scy - p[1]) * outDy < -0.0004;
                };
                if (!isInside()) return;

                double targetX = p[0] + outDx * 0.0045, targetY = p[1] + outDy * 0.0045;
                int kc = 0; try { kc = s.KeyPointCount; } catch { }
                for (int ki = kc - 1; ki >= 1 && isInside(); ki--) {
                    try { s.SetKeyPoint(ki, targetX, targetY, 0); } catch { }
                }
                if (isInside()) {
                    try { s.RotationAngle = s.RotationAngle + Math.PI; } catch { }
                }
            } catch { }
        }

        public bool Radius(D.DrawingView v, RadiusGroup g, double[] textPos){
            try {
                var d = dims.AddRadius(Ref(v, g.Leader.Tag));
                EnsureStyle(d, StyleName);
                Created++;
                try { if (g.Count > 1) d.PrefixString = DrawingPlan.RadiusPrefix(g.Count); } catch { }
                PlaceAndGuardCallout(d, textPos, () => EnsureInwardRadiusTerminator(d));
                return true;
            } catch (Exception e) { Failed++; Notes.Add("圆角 R" + g.RadiusMm + " 标不上：" + e.Message); return false; }
        }

        // 半径标注确保箭头落在弧外侧朝圆心指（朝里指），而不是缩在圆角内部从内朝外指
        static void EnsureInwardRadiusTerminator(S.Dimension d){
            if (d == null) return;
            try {
                if (d.KeyPointCount < 3) return;
                double x0, y0, x1, y1, x2, y2, z; F.KeyPointType kt; int h;
                d.GetKeyPoint(0, out x0, out y0, out z, out kt, out h);
                d.GetKeyPoint(1, out x1, out y1, out z, out kt, out h);
                d.GetKeyPoint(2, out x2, out y2, out z, out kt, out h);
                if (DrawingStyleRules.ShouldFlipRadiusTerminator(x0, y0, x1, y1, x2, y2)) {
                    d.TerminatorPosition = !d.TerminatorPosition;
                }
            } catch (Exception e) { Log.Write("DrawingRadiusTerminator", e); }
        }

        // 引线式尺寸的文字挪到 textPos（图纸坐标）：直径/半径固定改 KP[4]（防 6 关键点延长弧误改 KP[5]），倒角改 KP[2]
        static void MoveText(S.Dimension d, double[] textPos){
            if (textPos == null) return;
            try { int k = DrawingStyleRules.CalloutTextKeyPointIndex(d.KeyPointCount); if (k >= 0) d.SetKeyPoint(k, textPos[0], textPos[1], 0); } catch (Exception e) { Log.Write("DrawingMoveText", e); }
        }

        // 放置引线标注、校准端符朝向，并按天工实际渲染出的文字架范围复核是否与已放文字重叠；
        // 若实测字体比预估宽/高导致撞到前一条文字，沿单调方向按重叠框并集外推避让并校验图纸/视图边界，
        // 杜绝双框夹缝间往复振荡或把文字推入标题栏 / 视图本体。
        void PlaceAndGuardCallout(S.Dimension d, double[] textPos, Action fixTerminator){
            MoveText(d, textPos);
            if (fixTerminator != null) fixTerminator();
            var guardBoxes = new List<double[]>(calloutBoxes.Count + hardBoxes.Count);
            guardBoxes.AddRange(calloutBoxes);
            guardBoxes.AddRange(hardBoxes);
            if (textPos != null && guardBoxes.Count > 0) {
                var origPos = new[] { textPos[0], textPos[1] };
                var tb0 = ReadCalloutShelfBox(d);
                double[] hit0 = tb0 == null ? null : FindOverlap(tb0, guardBoxes);
                if (tb0 != null && hit0 != null) {
                    double sd0 = hit0[1] - tb0[3] - 0.0018;
                    double su0 = hit0[3] - tb0[1] + 0.0018;
                    int firstDir = Math.Abs(sd0) <= Math.Abs(su0) ? -1 : 1;
                    double[] bestPos = origPos;
                    int bestOverlaps = CountOverlaps(tb0, guardBoxes);
                    bool solved = false;
                    foreach (int dir in new[] { firstDir, -firstDir }) {
                        if (dir != firstDir) {
                            MoveText(d, origPos);
                            if (fixTerminator != null) fixTerminator();
                        }
                        var curPos = new[] { origPos[0], origPos[1] };
                        for (int attempt = 0; attempt < 6; attempt++) {
                            var tb = ReadCalloutShelfBox(d);
                            if (tb == null) break;
                            double minY, maxY;
                            int ov = OverlapYUnion(tb, guardBoxes, out minY, out maxY);
                            if (ov == 0) { bestPos = curPos; bestOverlaps = 0; solved = true; break; }
                            double dy = dir < 0 ? (minY - tb[3] - 0.0018) : (maxY - tb[1] + 0.0018);
                            if (Math.Abs(dy) < 1e-6) break;
                            var pred = new[] { tb[0], tb[1] + dy, tb[2], tb[3] + dy };
                            if (Space != null && !Space.InsideAndClearOfViews(pred)) break;
                            var nextPos = new[] { curPos[0], curPos[1] + dy };
                            MoveText(d, nextPos);
                            if (fixTerminator != null) fixTerminator();
                            var nextTb = ReadCalloutShelfBox(d);
                            if (nextTb == null) break;
                            if (Space != null && !Space.InsideAndClearOfViews(nextTb)) break;
                            curPos = nextPos;
                            int nextOv = CountOverlaps(nextTb, guardBoxes);
                            if (nextOv < bestOverlaps) { bestOverlaps = nextOv; bestPos = curPos; }
                            if (nextOv == 0) { solved = true; break; }
                        }
                        if (solved) break;
                    }
                    if (!solved) {
                        // 垂直微调仍未脱困（例如倒角文字落在竖向坐标数字带内）：沿水平方向推出重叠框外侧
                        foreach (int hdir in new[] { 1, -1 }) {
                            MoveText(d, origPos);
                            if (fixTerminator != null) fixTerminator();
                            var curPos = new[] { origPos[0], origPos[1] };
                            for (int attempt = 0; attempt < 4; attempt++) {
                                var tb = ReadCalloutShelfBox(d);
                                if (tb == null) break;
                                double minX, maxX;
                                int ov = OverlapXUnion(tb, guardBoxes, out minX, out maxX);
                                if (ov == 0) { bestPos = curPos; bestOverlaps = 0; solved = true; break; }
                                double dx = hdir > 0 ? (maxX - tb[0] + 0.0022) : (minX - tb[2] - 0.0022);
                                if (Math.Abs(dx) < 1e-6) break;
                                var pred = new[] { tb[0] + dx, tb[1], tb[2] + dx, tb[3] };
                                if (Space != null && !Space.InsideAndClearOfViews(pred)) break;
                                var nextPos = new[] { curPos[0] + dx, curPos[1] };
                                MoveText(d, nextPos);
                                if (fixTerminator != null) fixTerminator();
                                var nextTb = ReadCalloutShelfBox(d);
                                if (nextTb == null) break;
                                if (Space != null && !Space.InsideAndClearOfViews(nextTb)) break;
                                curPos = nextPos;
                                int nextOv = CountOverlaps(nextTb, guardBoxes);
                                if (nextOv < bestOverlaps) { bestOverlaps = nextOv; bestPos = curPos; }
                                if (nextOv == 0) { solved = true; break; }
                            }
                            if (solved) break;
                        }
                    }
                    if (!solved) {
                        MoveText(d, bestPos);
                        if (fixTerminator != null) fixTerminator();
                    }
                }
            }
            RecordCalloutShelf(d);
        }

        static int OverlapXUnion(double[] r, List<double[]> boxes, out double minX, out double maxX){
            minX = double.MaxValue; maxX = double.MinValue;
            int n = 0;
            foreach (var u in boxes) {
                if (r[0] < u[2] && u[0] < r[2] && r[1] < u[3] && u[1] < r[3]) {
                    if (u[0] < minX) minX = u[0];
                    if (u[2] > maxX) maxX = u[2];
                    n++;
                }
            }
            return n;
        }

        static int CountOverlaps(double[] r, List<double[]> boxes){
            int n = 0;
            foreach (var u in boxes) {
                if (r[0] < u[2] && u[0] < r[2] && r[1] < u[3] && u[1] < r[3]) n++;
            }
            return n;
        }

        static int OverlapYUnion(double[] r, List<double[]> boxes, out double minY, out double maxY){
            minY = double.MaxValue; maxY = double.MinValue;
            int n = 0;
            foreach (var u in boxes) {
                if (r[0] < u[2] && u[0] < r[2] && r[1] < u[3] && u[1] < r[3]) {
                    if (u[1] < minY) minY = u[1];
                    if (u[3] > maxY) maxY = u[3];
                    n++;
                }
            }
            return n;
        }

        void RecordCalloutShelf(S.Dimension d){
            var tb = ReadCalloutShelfBox(d);
            if (tb != null) {
                calloutBoxes.Add(tb);
                if (Space != null) Space.Add(tb[0] - 0.0008, tb[1] - 0.001, tb[2] + 0.0008, tb[3] + 0.001);
            } else {
                Occupy(d);
            }
        }

        // 读取引线标注的真实文字架矩形（不含斜引线本身，避免向下斜引线导致 Range.y1 虚高产生假碰撞或挡死整片空白）：
        //   · AddRadialDiameter / AddRadius (kps=5 或 6)：KP[3]=文字中心，KP[4]=横线外端；
        //   · AddChamfer Perpendicular (kps=3)：KP[1]=横线外端，KP[2]=文字中心。
        static double[] ReadCalloutShelfBox(S.Dimension d){
            if (d == null) return null;
            try {
                int kc = d.KeyPointCount;
                double cx, cy, ex, ey, z; F.KeyPointType kt; int h;
                if (kc >= 5) {
                    d.GetKeyPoint(3, out cx, out cy, out z, out kt, out h);
                    d.GetKeyPoint(4, out ex, out ey, out z, out kt, out h);
                } else if (kc == 3) {
                    d.GetKeyPoint(2, out cx, out cy, out z, out kt, out h);
                    d.GetKeyPoint(1, out ex, out ey, out z, out kt, out h);
                } else {
                    double a, b, c, e; d.Range(out a, out b, out c, out e);
                    return new[] { a, b, c, e };
                }
                var tb = DrawingStyleRules.CalloutShelfBox(cx, cy, ex, ey);
                if (tb[2] <= tb[0] + 0.002 || tb[3] <= tb[1] + 0.002) {
                    double a, b, c, e; d.Range(out a, out b, out c, out e);
                    return new[] { a, b, c, e };
                }
                return tb;
            } catch { return null; }
        }

        static double[] FindOverlap(double[] r, List<double[]> boxes){
            foreach (var u in boxes) {
                if (r[0] < u[2] && u[0] < r[2] && r[1] < u[3] && u[1] < r[3]) return u;
            }
            return null;
        }

        // 倒角标注：采用公司人图一致的 igDimChamferModePerpendicular（垂直于倒角斜边的单箭头引出「4-C4 / C2」），
        // 彻底替代此前 AlongAxis 生成的窄双箭头挤块与 90° 竖排歪字；失败时平滑回退到带引线文字。
        public bool Chamfer(D.DrawingView v, RadiusGroup g, IList<DwgEdge> allEdges, double[] textPos){
            var l = g.Leader;
            double mx = (l.X1 + l.X2) / 2, my = (l.Y1 + l.Y2) / 2;
            var adj = DrawingStyleRules.ChamferReferenceEdge(l, allEdges);
            if (adj != null && adj.Tag != null && l.Tag != null) {
                S.Dimension d = null;
                try {
                    var p1 = ToSheet(v, mx, my);
                    var p2 = ToSheet(v, (adj.X1 + adj.X2) / 2, (adj.Y1 + adj.Y2) / 2);
                    // 实测（2026-11-21 / 2026-11-23）：第 1 参数是正交参考边，第 2 参数是倒角斜边；
                    // Perpendicular 模式与公司 100% 人图一致，输出干净的 45° 单箭头「4-C4 / C2」。
                    d = dims.AddChamfer(
                        Ref(v, adj.Tag), p2[0], p2[1], 0, false,
                        Ref(v, l.Tag), p1[0], p1[1], 0, false,
                        S.DimChamferModeConstants.igDimChamferModePerpendicular);
                    EnsureStyle(d, StyleName);
                    if (Math.Abs(d.Value * 1000.0 - g.RadiusMm) <= 0.08) {
                        if (g.Count > 1) try { d.PrefixString = g.Count + "-"; } catch { }
                        PlaceAndGuardCallout(d, textPos, () => { try { d.TerminatorPosition = true; } catch { } });
                        Created++;
                        return true;
                    }
                    try { d.Delete(); } catch { }
                } catch (Exception ex) {
                    if (d != null) try { d.Delete(); } catch { }
                    Log.Write("DrawingAddChamfer", ex);
                }
            }
            return Note(v, l, mx, my, DrawingPlan.ChamferText(g.Count, g.RadiusMm), textPos) != null;
        }

        // 引线文字（倒角回退、腰孔、刻字、窄退刀槽直径）：箭头挂在图元上 (px,py 视图坐标)，文字放在 textPos（图纸坐标）。
        // 添加折点后读取天工实际绑定的箭头点 KP[0]、折点 KP[1] 与实测文字宽度 actualW，在 forceWest==null 与显式西向两种模式下均一步校准左边界与图框翻转，使文字恒落在引线钝角内（θ ∈ [110°, 171°]）。
        public S.Balloon Note(D.DrawingView v, DwgEdge e, double px, double py, string text, double[] textPos, double[] anchorSheet = null, bool? forceWest = null, double? desiredWestElbowX = null){
            try {
                var p = (anchorSheet != null && anchorSheet.Length >= 2) ? anchorSheet : ToSheet(v, px, py);
                double sw = Space != null ? Space.SheetW : 0.420;
                var bs = (S.Balloons)sheet.Balloons;
                var b = bs.AddByTerminator(Ref(v, e.Tag), p[0], p[1], 0, false);
                EnsureStyle(b, StyleName);
                try { b.Callout = 1; } catch { }
                try { b.CalloutTextWidthMode = S.DimCalloutTextWidthModeConstants.igDimCalloutFitToContent; } catch { }
                EnsureReadableNoteTextScale(b);
                b.BalloonText = text;
                if (textPos != null) {
                    try { b.AddVertex(textPos[0], textPos[1], 0); } catch (Exception ex) { Log.Write("DrawingNoteVertex", ex); }
                    if (b.KeyPointCount >= 2) {
                        // 先临时置为 DefaultRight+West 量取纯文字架真实宽度 (k1x - textPos[0])，完全不受箭头点 KP[0] 与 Range 外包框干扰
                        try { ApplyBalloonTextSide(b, true); } catch { }
                        double k0x, k0y, k1x, k1y, kz;
                        F.KeyPointType kt; int kh;
                        b.GetKeyPoint(0, out k0x, out k0y, out kz, out kt, out kh);
                        b.GetKeyPoint(1, out k1x, out k1y, out kz, out kt, out kh);
                        double actualW = k1x - textPos[0];
                        if (actualW <= 0.003 || actualW >= 0.180) {
                            actualW = Math.Max(0.010, DwgSpace.TextWidth(text ?? "") + 0.004);
                        }
                        double elbowY = textPos[1];
                        if (!forceWest.HasValue && Math.Abs(k0y - elbowY) < 0.0025) {
                            elbowY = elbowY > 0.056 ? (k0y - 0.0055) : (k0y + 0.0055);
                        }
                        bool finalWest;
                        double targetElbowX, exactLeftX;
                        DrawingStandardsRules.PlanObtuseBalloonPlacement(
                            k0x, k0y, textPos[0], elbowY, actualW, sw, forceWest, desiredWestElbowX,
                            out finalWest, out targetElbowX, out exactLeftX);
                        if (finalWest && Math.Abs(k1x - targetElbowX) <= 0.0015 && Math.Abs(elbowY - textPos[1]) <= 0.001) {
                            // 当前已在精确西向钝角位置，无需重建（东向必须重建，避免从 West 原地切 East 导致横折线穿过文字中部）
                        } else if (actualW > 0.003 && actualW < 0.180) {
                            try { b.Delete(); } catch { }
                            b = bs.AddByTerminator(Ref(v, e.Tag), p[0], p[1], 0, false);
                            EnsureStyle(b, StyleName);
                            try { b.Callout = 1; } catch { }
                            try { b.CalloutTextWidthMode = S.DimCalloutTextWidthModeConstants.igDimCalloutFitToContent; } catch { }
                            EnsureReadableNoteTextScale(b);
                            b.BalloonText = text;
                            try { b.AddVertex(exactLeftX, elbowY, 0); } catch { }
                            try { ApplyBalloonTextSide(b, finalWest); } catch { OrientBalloonObtuse(b, sw, finalWest); }
                        } else {
                            OrientBalloonObtuse(b, sw, forceWest);
                        }
                    } else {
                        OrientBalloonObtuse(b, sw, forceWest);
                    }
                }
                Created++;
                Occupy(b);
                try {
                    double rx0, ry0, rx1, ry1;
                    b.Range(out rx0, out ry0, out rx1, out ry1);
                    if (rx1 > rx0 + 1e-5 && ry1 > ry0 + 1e-5) calloutBoxes.Add(new[] { rx0, ry0, rx1, ry1 });
                } catch { }
                return b;
            } catch (Exception ex) { Failed++; Notes.Add("「" + text + "」引线没挂上：" + ex.Message); return null; }
        }

        static void EnsureReadableNoteTextScale(S.Balloon b){
            if (b == null) return;
            try {
                var st = b.Style;
                if (st != null && st.Height > 1e-4 && st.Height < 0.0019) {
                    b.TextScale = Math.Round(0.00205 / st.Height, 2);
                }
            } catch { }
        }

        public static void OrientBalloonObtuse(S.Balloon b, double sheetW, bool? forceWest = null){
            bool dummy;
            OrientBalloonObtuse(b, sheetW, forceWest, out dummy);
        }

        public static void OrientBalloonObtuse(S.Balloon b, double sheetW, bool? forceWest, out bool appliedWest){
            appliedWest = false;
            if (b == null) return;
            try {
                if (b.KeyPointCount < 2) return;
                double k0x, k0y, k1x, k1y, kz;
                F.KeyPointType kt;
                int kh;
                b.GetKeyPoint(0, out k0x, out k0y, out kz, out kt, out kh);
                b.GetKeyPoint(1, out k1x, out k1y, out kz, out kt, out kh);
                bool goWest = forceWest.HasValue
                    ? forceWest.Value
                    : DrawingStandardsRules.ChooseObtuseTextWestSide(k0x, k1x);
                ApplyBalloonTextSide(b, goWest);
                if (!forceWest.HasValue && sheetW > 0.05) {
                    double rx0, ry0, rx1, ry1;
                    b.Range(out rx0, out ry0, out rx1, out ry1);
                    double textSpan = goWest ? Math.Max(0.010, k1x - rx0) : Math.Max(0.010, rx1 - k1x);
                    if (goWest && rx0 < 0.004 && k1x + textSpan <= sheetW - 0.004) {
                        goWest = false;
                        ApplyBalloonTextSide(b, false);
                    } else if (!goWest && rx1 > sheetW - 0.004 && k1x - textSpan >= 0.004) {
                        goWest = true;
                        ApplyBalloonTextSide(b, true);
                    }
                }
                appliedWest = goWest;
            } catch (Exception ex) { Log.Write("DrawingOrientBalloonObtuse", ex); }
        }

        static void ApplyBalloonTextSide(S.Balloon b, bool goWest){
            if (goWest) {
                b.CalloutLeaderTextConnectionPoint = S.DimCalloutLeaderTextConnectionPointConstants.igDimCalloutLeaderTextConnectionPointDefaultRight;
                b.CalloutBalloonBreaklineDirection = S.DimCalloutBalloonBreaklineDirectionConstants.igDimCalloutBalloonBreaklineDirectionWest;
            } else {
                b.CalloutLeaderTextConnectionPoint = S.DimCalloutLeaderTextConnectionPointConstants.igDimCalloutLeaderTextConnectionPointDefaultLeft;
                b.CalloutBalloonBreaklineDirection = S.DimCalloutBalloonBreaklineDirectionConstants.igDimCalloutBalloonBreaklineDirectionEast;
            }
        }

        // 开口槽（U 型半圆槽底及平底矩形槽）平行槽宽线性标注（如角垫片 2-32 / 23、边垫片 32、斜边平底槽 16），支持断裂视图坐标映射与越界硬拦截
        public bool OpenSlotWidth(D.DrawingView v, OpenSlotGroup g, double scale, double[] cbox, Func<double, bool, double> mapBrokenCoord = null){
            if (v == null || g == null || g.Leader == null || g.Leader.Line1 == null || g.Leader.Line2 == null) return false;
            var s = g.Leader;
            if (s.Line1.Tag == null || s.Line2.Tag == null) return false;
            S.Dimension d = null;
            try {
                // 取靠近槽口 78% 位置落点，使尺寸线自然跨在槽口附近，既方便伸出槽口外，也可干净落在直槽口通道内
                double a1x = Math.Abs(s.Line1.X1 - s.MouthX1) + Math.Abs(s.Line1.Y1 - s.MouthY1) < Math.Abs(s.Line1.X2 - s.MouthX1) + Math.Abs(s.Line1.Y2 - s.MouthY1) ? s.Line1.X2 : s.Line1.X1;
                double a1y = Math.Abs(s.Line1.X1 - s.MouthX1) + Math.Abs(s.Line1.Y1 - s.MouthY1) < Math.Abs(s.Line1.X2 - s.MouthX1) + Math.Abs(s.Line1.Y2 - s.MouthY1) ? s.Line1.Y2 : s.Line1.Y1;
                double a2x = Math.Abs(s.Line2.X1 - s.MouthX2) + Math.Abs(s.Line2.Y1 - s.MouthY2) < Math.Abs(s.Line2.X2 - s.MouthX2) + Math.Abs(s.Line2.Y2 - s.MouthY2) ? s.Line2.X2 : s.Line2.X1;
                double a2y = Math.Abs(s.Line2.X1 - s.MouthX2) + Math.Abs(s.Line2.Y1 - s.MouthY2) < Math.Abs(s.Line2.X2 - s.MouthX2) + Math.Abs(s.Line2.Y2 - s.MouthY2) ? s.Line2.Y2 : s.Line2.Y1;

                double q1x = a1x + (s.MouthX1 - a1x) * 0.78, q1y = a1y + (s.MouthY1 - a1y) * 0.78;
                double q2x = a2x + (s.MouthX2 - a2x) * 0.78, q2y = a2y + (s.MouthY2 - a2y) * 0.78;
                var p1 = ToSheet(v, q1x, q1y);
                var p2 = ToSheet(v, q2x, q2y);
                var pc = ToSheet(v, s.Cx, s.Cy);
                var pm = ToSheet(v, (s.MouthX1 + s.MouthX2) * 0.5, (s.MouthY1 + s.MouthY2) * 0.5);
                if (mapBrokenCoord != null) {
                    p1 = new[] { mapBrokenCoord(p1[0], true), mapBrokenCoord(p1[1], false) };
                    p2 = new[] { mapBrokenCoord(p2[0], true), mapBrokenCoord(p2[1], false) };
                    pc = new[] { mapBrokenCoord(pc[0], true), mapBrokenCoord(pc[1], false) };
                    pm = new[] { mapBrokenCoord(pm[0], true), mapBrokenCoord(pm[1], false) };
                }
                double openDx = pm[0] - pc[0], openDy = pm[1] - pc[1];

                d = dims.AddDistanceBetweenObjects(Ref(v, s.Line1.Tag), p1[0], p1[1], 0, false, Ref(v, s.Line2.Tag), p2[0], p2[1], 0, false);
                EnsureStyle(d, StyleName);
                if (s.Line1.IsVertical) {
                    try { d.SetOrientation(S.DimensionOrientationConstants.igOrientationHorizontal); } catch { }
                } else if (s.Line1.IsHorizontal) {
                    try { d.SetOrientation(S.DimensionOrientationConstants.igOrientationVertical); } catch { }
                }
                if (Math.Abs(d.Value * 1000.0 - g.WidthMm) > 0.15) {
                    d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeImplied;
                    d.MeasurementAxisDirection = true;
                }
                if (Math.Abs(d.Value * 1000.0 - g.WidthMm) > 0.15) {
                    d.MeasurementAxisDirection = false;
                }
                if (Math.Abs(d.Value * 1000.0 - g.WidthMm) > 0.15) {
                    try { d.Delete(); } catch { }
                    d = null;
                    return false;
                }
                if (g.Count > 1) {
                    try { d.PrefixString = g.Count + "-"; } catch { }
                }
                ApplyLinearTerminator(d, scale);

                double sw = Space != null ? Space.SheetW : 0.420;
                double sh = Space != null ? Space.SheetH : 0.297;
                string shownTxt = (g.Count > 1 ? g.Count + "-" : "") + g.WidthMm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                double halfTextW = Math.Max(0.0038, DwgSpace.TextWidth(shownTxt) * 0.55 + 0.0016);
                bool isOrthoSlot = s.Line1.IsVertical || s.Line1.IsHorizontal;
                double openLen = Math.Sqrt(openDx * openDx + openDy * openDy);
                double ux = openLen > 1e-6 ? openDx / openLen : 0.0;
                double uy = openLen > 1e-6 ? openDy / openLen : 1.0;
                double[] tracks = {
                    0.0065, -0.0065, 0.0095, -0.0095, 0.0135, -0.0135,
                    0.0175, -0.0175, 0.0220, -0.0220, 0.0040, -0.0040,
                    0.0018, -0.0018, 0.0
                };
                double bestTrack = 0.0;
                double bestScore = double.MaxValue;
                for (int i = 0; i < tracks.Length; i++) {
                    double tr = tracks[i];
                    try { d.TrackDistance = tr; } catch { continue; }
                    double rx0, ry0, rx1, ry1;
                    d.Range(out rx0, out ry0, out rx1, out ry1);
                    if (rx0 < 0.005 || ry0 < 0.0445 || rx1 > sw - 0.005 || ry1 > sh - 0.005) continue;
                    double tx = (rx0 + rx1) * 0.5, ty = (ry0 + ry1) * 0.5;
                    try {
                        int kc = d.KeyPointCount;
                        if (kc > 0) {
                            double kx, ky, kz; F.KeyPointType kt; int hh;
                            d.GetKeyPoint(kc - 1, out kx, out ky, out kz, out kt, out hh);
                            if (Math.Abs(kx) > 1e-6 || Math.Abs(ky) > 1e-6) { tx = kx; ty = ky; }
                        }
                    } catch { }
                    // 仅拿尺寸数字框（不含必然穿过坐标带的尺寸界线！）与已有引线框及真实坐标数字做防叠比对，
                    // 避免顶部/侧边坐标尺寸带把延伸线误判为重叠而把「32」逼回 U 槽内部压在中心 0 基准线上。
                    var textBox = new[] { tx - halfTextW, ty - 0.0032, tx + halfTextW, ty + 0.0032 };
                    if (textBox[0] < 0.005 || textBox[1] < 0.0445 || textBox[2] > sw - 0.005 || textBox[3] > sh - 0.005) continue;
                    double textMouth = (tx - pm[0]) * ux + (ty - pm[1]) * uy;
                    double textCenter = (tx - pc[0]) * ux + (ty - pc[1]) * uy;
                    int ovCall = CountOverlaps(textBox, calloutBoxes);
                    int ovDimTxt = Space != null ? Space.CountDimTextOverlaps(textBox) : 0;
                    int ovHardBand = CountOverlaps(textBox, hardBoxes);
                    double straddlePen = (textMouth > -0.0044 && textMouth < 0.0046) ? 12.0 : 0.0;
                    double bottomPen = (textMouth <= -0.0044 && textCenter < 0.0010) ? 5.0 : 0.0;
                    double insidePen = (isOrthoSlot && textMouth <= -0.0010) ? 3.6 : (textMouth <= -0.0010 ? 0.8 : 0.0);
                    double outsideBonus = (textMouth >= 0.0046) ? -1.4 : 0.0;
                    double score = (ovCall + ovDimTxt) * 18.0 + ovHardBand * 2.2 + straddlePen + bottomPen + insidePen + outsideBonus + Math.Abs(tr) * 11.0;
                    if (score < bestScore) { bestScore = score; bestTrack = tr; }
                }
                if (bestScore >= double.MaxValue * 0.5) {
                    // 所有轨道均越出图框（如断裂视图引线外甩）：立即删除越界尺寸，绝不允许飞出纸面（[OOB!]）
                    try { d.Delete(); } catch { }
                    d = null;
                    return false;
                }
                try { d.TrackDistance = bestTrack; } catch { }
                double fx0, fy0, fx1, fy1;
                d.Range(out fx0, out fy0, out fx1, out fy1);
                if (fx0 < 0.004 || fy0 < 0.044 || fx1 > sw - 0.004 || fy1 > sh - 0.004) {
                    try { d.Delete(); } catch { }
                    d = null;
                    return false;
                }
                Created++;
                Occupy(d);
                if (fx1 > fx0 + 1e-5 && fy1 > fy0 + 1e-5) calloutBoxes.Add(new[] { fx0, fy0, fx1, fy1 });
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingOpenSlotWidth", e);
                return false;
            }
        }

        // 斜向平底矩形开口槽的槽深线性标注（正交槽深已由坐标串表达，仅针对无法进正交坐标串的斜向槽补标垂直槽深）
        public bool OpenSlotDepth(D.DrawingView v, OpenSlotFeature s, double scale, Func<double, bool, double> mapBrokenCoord = null){
            if (v == null || s == null || !s.IsFlatBottom || s.FloorLine == null || s.Line1 == null) return false;
            if (s.FloorLine.Tag == null || s.Line1.Tag == null) return false;
            if (s.Line1.IsHorizontal || s.Line1.IsVertical) return false;
            S.Dimension d = null;
            try {
                var pf = ToSheet(v, s.Cx, s.Cy);
                var pm = ToSheet(v, s.MouthX1, s.MouthY1);
                if (mapBrokenCoord != null) {
                    pf = new[] { mapBrokenCoord(pf[0], true), mapBrokenCoord(pf[1], false) };
                    pm = new[] { mapBrokenCoord(pm[0], true), mapBrokenCoord(pm[1], false) };
                }
                d = dims.AddDistanceBetweenObjects(Ref(v, s.FloorLine.Tag), pf[0], pf[1], 0, false, Ref(v, s.Line1.Tag), pm[0], pm[1], 0, true);
                EnsureStyle(d, StyleName);
                d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeImplied;
                d.MeasurementAxisDirection = true;
                if (Math.Abs(d.Value * 1000.0 - s.DepthMm) > 0.25) {
                    d.MeasurementAxisDirection = false;
                }
                if (Math.Abs(d.Value * 1000.0 - s.DepthMm) > 0.25) {
                    try { d.Delete(); } catch { }
                    d = null;
                    return false;
                }
                ApplyLinearTerminator(d, scale);
                double sw = Space != null ? Space.SheetW : 0.420;
                double sh = Space != null ? Space.SheetH : 0.297;
                var guard = new List<double[]>(calloutBoxes.Count + hardBoxes.Count);
                guard.AddRange(calloutBoxes);
                guard.AddRange(hardBoxes);
                double[] tracks = { 0.0065, -0.0065, 0.0095, -0.0095, 0.0130, -0.0130, 0.0040, -0.0040 };
                double bestTrack = 0.0, bestScore = double.MaxValue;
                for (int i = 0; i < tracks.Length; i++) {
                    double tr = tracks[i];
                    try { d.TrackDistance = tr; } catch { continue; }
                    double rx0, ry0, rx1, ry1;
                    d.Range(out rx0, out ry0, out rx1, out ry1);
                    if (rx0 < 0.005 || ry0 < 0.0445 || rx1 > sw - 0.005 || ry1 > sh - 0.005) continue;
                    int ov = CountOverlaps(new[] { rx0, ry0, rx1, ry1 }, guard);
                    double score = ov * 14.0 + Math.Abs(tr) * 15.0;
                    if (score < bestScore) { bestScore = score; bestTrack = tr; }
                }
                if (bestScore >= double.MaxValue * 0.5) {
                    try { d.Delete(); } catch { }
                    d = null;
                    return false;
                }
                try { d.TrackDistance = bestTrack; } catch { }
                Created++;
                Occupy(d);
                double fx0, fy0, fx1, fy1;
                d.Range(out fx0, out fy0, out fx1, out fy1);
                if (fx1 > fx0 + 1e-5 && fy1 > fy0 + 1e-5) calloutBoxes.Add(new[] { fx0, fy0, fx1, fy1 });
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingOpenSlotDepth", e);
                return false;
            }
        }

        // 斜向平底矩形开口槽沿所在斜边的定位尺寸（如 020.par 右侧 45° 斜边上的 24×25 平底开口槽：无半圆圆心入 XY 坐标链，必须标出槽壁到斜边端角沿斜边方向的距离）
        public bool OpenSlotSlantLocation(D.DrawingView v, OpenSlotFeature s, IList<DwgEdge> viewEdges, double scale, Func<double, bool, double> mapBrokenCoord = null){
            if (v == null || s == null || !s.IsFlatBottom || s.Line1 == null || s.Line2 == null || viewEdges == null) return false;
            if (s.Line1.IsHorizontal || s.Line1.IsVertical) return false;
            const double ptTol = 1.5e-4;
            double wx = s.Line1.X2 - s.Line1.X1, wy = s.Line1.Y2 - s.Line1.Y1;
            double wl = Math.Sqrt(wx * wx + wy * wy);
            if (wl < 1e-6) return false;
            wx /= wl; wy /= wl;

            DwgEdge bestHost = null;
            DwgEdge bestWall = null;
            double bestMx = 0, bestMy = 0, bestCx = 0, bestCy = 0;
            foreach (var e in viewEdges) {
                if (e == null || e.Kind != DwgKind.Line || e.Tag == null || e.Length < 0.003) continue;
                if (ReferenceEquals(e, s.Line1) || ReferenceEquals(e, s.Line2) || ReferenceEquals(e, s.FloorLine)
                    || ReferenceEquals(e, s.ChamferLine1) || ReferenceEquals(e, s.ChamferLine2)) continue;
                double ex = e.X2 - e.X1, ey = e.Y2 - e.Y1;
                double el = Math.Sqrt(ex * ex + ey * ey);
                if (el < 1e-6) continue;
                // 所在外轮廓斜边与槽壁互相垂直（即与平底槽底平行）
                if (Math.Abs((ex / el) * wx + (ey / el) * wy) > 0.12) continue;

                for (int side = 1; side <= 2; side++) {
                    double mx = side == 1 ? s.MouthX1 : s.MouthX2;
                    double my = side == 1 ? s.MouthY1 : s.MouthY2;
                    var wall = side == 1 ? s.Line1 : s.Line2;
                    bool hit1 = Math.Abs(e.X1 - mx) <= ptTol && Math.Abs(e.Y1 - my) <= ptTol;
                    bool hit2 = !hit1 && Math.Abs(e.X2 - mx) <= ptTol && Math.Abs(e.Y2 - my) <= ptTol;
                    if (!hit1 && !hit2) continue;
                    double cx = hit1 ? e.X2 : e.X1;
                    double cy = hit1 ? e.Y2 : e.Y1;
                    // 优先选靠上方/左侧起始角点的共线斜边段（符合从上/左基准起算习惯）
                    if (bestHost == null || cy > bestCy + 1e-4 || (Math.Abs(cy - bestCy) <= 1e-4 && cx < bestCx)) {
                        bestHost = e; bestWall = wall;
                        bestMx = mx; bestMy = my; bestCx = cx; bestCy = cy;
                    }
                }
            }
            if (bestHost == null || bestWall == null || bestWall.Tag == null) return false;

            S.Dimension d = null;
            try {
                double expectedM = bestHost.Length;
                var pm = ToSheet(v, bestMx, bestMy);
                var pcorn = ToSheet(v, bestCx, bestCy);
                var pSlotCenter = ToSheet(v, s.Cx, s.Cy);
                var pSlotMouthMid = ToSheet(v, (s.MouthX1 + s.MouthX2) * 0.5, (s.MouthY1 + s.MouthY2) * 0.5);
                if (mapBrokenCoord != null) {
                    pm = new[] { mapBrokenCoord(pm[0], true), mapBrokenCoord(pm[1], false) };
                    pcorn = new[] { mapBrokenCoord(pcorn[0], true), mapBrokenCoord(pcorn[1], false) };
                    pSlotCenter = new[] { mapBrokenCoord(pSlotCenter[0], true), mapBrokenCoord(pSlotCenter[1], false) };
                    pSlotMouthMid = new[] { mapBrokenCoord(pSlotMouthMid[0], true), mapBrokenCoord(pSlotMouthMid[1], false) };
                }
                double openDx = pSlotMouthMid[0] - pSlotCenter[0], openDy = pSlotMouthMid[1] - pSlotCenter[1];
                double openLen = Math.Sqrt(openDx * openDx + openDy * openDy);
                double ux = openLen > 1e-6 ? openDx / openLen : 0.0;
                double uy = openLen > 1e-6 ? openDy / openLen : 1.0;

                try {
                    d = dims.AddLength(Ref(v, bestHost.Tag));
                    EnsureStyle(d, StyleName);
                    if (Math.Abs(d.Value - expectedM) > 2.5e-4) {
                        try { d.Delete(); } catch { }
                        d = null;
                    }
                } catch { if (d != null) { try { d.Delete(); } catch { } d = null; } }

                if (d == null) {
                    d = dims.AddDistanceBetweenObjects(Ref(v, bestWall.Tag), pm[0], pm[1], 0, false, Ref(v, bestHost.Tag), pcorn[0], pcorn[1], 0, true);
                    EnsureStyle(d, StyleName);
                    d.MeasurementAxisEx = S.DimAxisModeConstants.igDimAxisModeImplied;
                    d.MeasurementAxisDirection = true;
                    if (Math.Abs(d.Value - expectedM) > 2.5e-4) d.MeasurementAxisDirection = false;
                    if (Math.Abs(d.Value - expectedM) > 2.5e-4) {
                        try { d.Delete(); } catch { }
                        d = null;
                        return false;
                    }
                }
                ApplyLinearTerminator(d, scale);

                double sw = Space != null ? Space.SheetW : 0.420;
                double sh = Space != null ? Space.SheetH : 0.297;
                double hostMidX = (pm[0] + pcorn[0]) * 0.5, hostMidY = (pm[1] + pcorn[1]) * 0.5;
                string shownTxt = Math.Round(expectedM * 1000.0, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                double halfTextW = Math.Max(0.0040, DwgSpace.TextWidth(shownTxt) * 0.55 + 0.0016);
                double[] tracks = { 0.0065, -0.0065, 0.0095, -0.0095, 0.0135, -0.0135, 0.0175, -0.0175 };
                double bestTrack = 0.0, bestScore = double.MaxValue;
                for (int i = 0; i < tracks.Length; i++) {
                    double tr = tracks[i];
                    try { d.TrackDistance = tr; } catch { continue; }
                    double rx0, ry0, rx1, ry1;
                    d.Range(out rx0, out ry0, out rx1, out ry1);
                    if (rx0 < 0.005 || ry0 < 0.0445 || rx1 > sw - 0.005 || ry1 > sh - 0.005) continue;
                    double tx = (rx0 + rx1) * 0.5, ty = (ry0 + ry1) * 0.5;
                    try {
                        int kc = d.KeyPointCount;
                        if (kc > 0) {
                            double kx, ky, kz; F.KeyPointType kt; int hh;
                            d.GetKeyPoint(kc - 1, out kx, out ky, out kz, out kt, out hh);
                            if (Math.Abs(kx) > 1e-6 || Math.Abs(ky) > 1e-6) { tx = kx; ty = ky; }
                        }
                    } catch { }
                    var textBox = new[] { tx - halfTextW, ty - 0.0032, tx + halfTextW, ty + 0.0032 };
                    double outProj = (tx - hostMidX) * ux + (ty - hostMidY) * uy;
                    int ovCall = CountOverlaps(textBox, calloutBoxes);
                    int ovDimTxt = Space != null ? Space.CountDimTextOverlaps(textBox) : 0;
                    double insidePen = outProj < 0.0020 ? 8.0 : -1.2;
                    double score = (ovCall + ovDimTxt) * 18.0 + insidePen + Math.Abs(tr) * 12.0;
                    if (score < bestScore) { bestScore = score; bestTrack = tr; }
                }
                if (bestScore >= double.MaxValue * 0.5) {
                    try { d.Delete(); } catch { }
                    d = null;
                    return false;
                }
                try { d.TrackDistance = bestTrack; } catch { }
                Created++;
                Occupy(d);
                double fx0, fy0, fx1, fy1;
                d.Range(out fx0, out fy0, out fx1, out fy1);
                if (fx1 > fx0 + 1e-5 && fy1 > fy0 + 1e-5) calloutBoxes.Add(new[] { fx0, fy0, fx1, fy1 });
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingOpenSlotSlantLoc", e);
                return false;
            }
        }

        // 两条平行线之间的距离（外形尺寸），horizontal=true 量水平距离，尺寸线放在视图真实轮廓外 gap（图纸米）：水平的放上方、竖直的放左边。
        public bool Distance(D.DrawingView v, DwgEdge a, DwgEdge b, bool horizontal, double gap, double[] contourBox = null, bool preferBreakLow = false){
            S.Dimension d = null;
            try {
                var box = ContourSheetBox(v, contourBox);
                Func<DwgEdge, double[]> pick = e => horizontal ? (e.Y1 > e.Y2 ? ToSheet(v, e.X1, e.Y1) : ToSheet(v, e.X2, e.Y2)) : (e.X1 < e.X2 ? ToSheet(v, e.X1, e.Y1) : ToSheet(v, e.X2, e.Y2));
                var pa = pick(a); var pb = pick(b);
                d = dims.AddDistanceBetweenObjects(Ref(v, a.Tag), pa[0], pa[1], 0, false, Ref(v, b.Tag), pb[0], pb[1], 0, false);
                EnsureStyle(d, StyleName);
                double expected = horizontal ? Math.Abs(b.X1 - a.X1) : Math.Abs(b.Y1 - a.Y1);
                TryAlignLinearMeasurement(d, horizontal, expected, true);
                double targetCoord = horizontal ? (box[3] + gap) : (box[0] - gap);
                double want = horizontal ? (targetCoord - Math.Min(pa[1], pb[1])) : (Math.Max(pa[0], pb[0]) - targetCoord);
                if (want < 0.005) want = 0.0075;
                double maxTrack = (horizontal ? (box[3] - box[1]) : (box[2] - box[0])) + gap + 0.025;
                PlaceLinearOutside(d, want, box, targetCoord, horizontal, !horizontal, maxTrack);
                double sc = 1.0; try { sc = v.ScaleFactor; } catch { }
                ApplyLinearTerminator(d, sc, box, horizontal, preferBreakLow);
                Created++; Occupy(d); return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Failed++; Log.Write("DrawingDistance", e); return false;
            }
        }

        // ---- Wave 1 新增原语：角度尺寸 / PCD 分度圆 / 车床线性直径 Ø / 阶梯式轴向线性尺寸 ----

        // 斜面 / 锥尖角度标注（原生 AddAngleBetweenObjects）：
        // 优先取远离交点 72% 处的点让天工直接落在张角扇区；若读到补角先切 d.AngleCompliment，若仍未变则临时切 dims.AngleCompliment 重建。
        public bool Angle(D.DrawingView v, AngleFeature af, double[] cbox){
            if (af == null || af.Edge1 == null || af.Edge2 == null || af.Edge1.Tag == null || af.Edge2.Tag == null) return false;
            S.Dimension d = null;
            bool oldCompl = false, flippedColl = false;
            try {
                var e1p = FarFromVertex(af.Edge1, af.VertexX, af.VertexY, 0.72);
                var e2p = FarFromVertex(af.Edge2, af.VertexX, af.VertexY, 0.72);
                var p1 = ToSheet(v, e1p[0], e1p[1]);
                var p2 = ToSheet(v, e2p[0], e2p[1]);
                d = dims.AddAngleBetweenObjects(Ref(v, af.Edge1.Tag), p1[0], p1[1], 0, false, Ref(v, af.Edge2.Tag), p2[0], p2[1], 0, false);
                EnsureStyle(d, StyleName);
                double gotDeg = d.Value * 180.0 / Math.PI;
                if (Math.Abs(gotDeg - af.AngleDeg) > 1.5 && Math.Abs((180.0 - gotDeg) - af.AngleDeg) <= 1.5) {
                    try { d.AngleCompliment = !d.AngleCompliment; } catch { }
                    gotDeg = d.Value * 180.0 / Math.PI;
                    if (Math.Abs(gotDeg - af.AngleDeg) > 1.5) {
                        try { d.Delete(); } catch { }
                        d = null;
                        try { oldCompl = dims.AngleCompliment; dims.AngleCompliment = !oldCompl; flippedColl = true; } catch { }
                        d = dims.AddAngleBetweenObjects(Ref(v, af.Edge1.Tag), p1[0], p1[1], 0, false, Ref(v, af.Edge2.Tag), p2[0], p2[1], 0, false);
                        EnsureStyle(d, StyleName);
                        gotDeg = d.Value * 180.0 / Math.PI;
                    }
                }
                if (Math.Abs(gotDeg - af.AngleDeg) > 1.5 && Math.Abs((360.0 - gotDeg) - af.AngleDeg) <= 1.5) {
                    try { d.AngleClockwise = !d.AngleClockwise; } catch { }
                    gotDeg = d.Value * 180.0 / Math.PI;
                }
                if (Math.Abs(gotDeg - af.AngleDeg) > 2.0) {
                    try { d.Delete(); } catch { }
                    return false;
                }
                try { if (Math.Abs(d.TrackDistance) < 0.005) d.TrackDistance = 0.009; } catch { }
                Created++; Occupy(d);
                if (!UnbrokenTempMode) {
                    try {
                        double ax0, ay0, ax1, ay1; d.Range(out ax0, out ay0, out ax1, out ay1);
                        if (ax1 > ax0 + 1e-4 && ay1 > ay0 + 1e-4) {
                            var ab = new[] { ax0 - 0.002, ay0 - 0.002, ax1 + 0.002, ay1 + 0.002 };
                            if (Space != null) Space.Add(ab);
                            hardBoxes.Add(ab);
                        }
                        int kc = d.KeyPointCount;
                        if (kc > 0) {
                            double tx, ty, tz; F.KeyPointType kt; int hh;
                            d.GetKeyPoint(kc - 1, out tx, out ty, out tz, out kt, out hh);
                            if (Math.Abs(tx) > 1e-6 || Math.Abs(ty) > 1e-6) {
                                var tb = new[] { tx - 0.009, ty - 0.006, tx + 0.009, ty + 0.006 };
                                if (Space != null) Space.Add(tb);
                                hardBoxes.Add(tb);
                            }
                        }
                    } catch { }
                }
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingAngle", e);
                return false;
            } finally {
                if (flippedColl) { try { dims.AngleCompliment = oldCompl; } catch { } }
            }
        }

        static double[] FarFromVertex(DwgEdge e, double vx, double vy, double frac){
            double d1 = (e.X1 - vx) * (e.X1 - vx) + (e.Y1 - vy) * (e.Y1 - vy);
            double d2 = (e.X2 - vx) * (e.X2 - vx) + (e.Y2 - vy) * (e.Y2 - vy);
            double nx = d1 >= d2 ? e.X2 : e.X1, ny = d1 >= d2 ? e.Y2 : e.Y1;
            double fx = d1 >= d2 ? e.X1 : e.X2, fy = d1 >= d2 ? e.Y1 : e.Y2;
            return new[] { nx + (fx - nx) * frac, ny + (fy - ny) * frac };
        }

        // 圆周均布孔的分度圆（PCD）中心线圆 + ØPCD 直径标注：
        // 优先走天工原生 BoltHoleCircles；失败时平滑回退在图纸层按中心线样式画分度圆并标直径。
        public bool PitchCircle(D.DraftDocument dft, D.DrawingView v, PcdPattern pcd, string centerStyle, double[] textPos){
            if (pcd == null || pcd.Holes.Count < 3) return false;
            object pcdCircleObj = null;
            bool nativeBhc = false;
            string prevStyle = GetActiveStyle(dft);
            try {
                if (!string.IsNullOrEmpty(centerStyle)) SetActiveStyle(dft, centerStyle);
                try {
                    var bhcs = (S.BoltHoleCircles)sheet.BoltHoleCircles;
                    if (pcd.CenterCircle != null && pcd.CenterCircle.Tag != null && pcd.Holes[0].Tag != null) {
                        var bhc = bhcs.AddBoltHoleCircleByCenterAndRadius(Ref(v, pcd.CenterCircle.Tag), 0, Ref(v, pcd.Holes[0].Tag), 0);
                        for (int i = 1; i < pcd.Holes.Count; i++) {
                            if (pcd.Holes[i].Tag != null) try { bhc.AddMember(Ref(v, pcd.Holes[i].Tag), 0); } catch { }
                        }
                        pcdCircleObj = bhc;
                        nativeBhc = true;
                    } else if (pcd.Holes[0].Tag != null && pcd.Holes[1].Tag != null && pcd.Holes[2].Tag != null) {
                        var bhc = bhcs.AddBoltHoleCircleBy3Points(Ref(v, pcd.Holes[0].Tag), 0, Ref(v, pcd.Holes[1].Tag), 0, Ref(v, pcd.Holes[2].Tag), 0);
                        for (int i = 3; i < pcd.Holes.Count; i++) {
                            if (pcd.Holes[i].Tag != null) try { bhc.AddMember(Ref(v, pcd.Holes[i].Tag), 0); } catch { }
                        }
                        pcdCircleObj = bhc;
                        nativeBhc = true;
                    }
                } catch (Exception ex) { Log.Write("DrawingBoltHoleCircle", ex); }

                if (pcdCircleObj == null) {
                    // 回退：在图纸 2D 层按细点画线画分度圆（坐标已按 ViewToSheet 换算，直径用视图比例换算）
                    var sc = ToSheet(v, pcd.Cx, pcd.Cy);
                    var sp = ToSheet(v, pcd.Cx + pcd.Radius, pcd.Cy);
                    double rSheet = Math.Abs(sp[0] - sc[0]);
                    if (rSheet > 1e-4) {
                        var c2 = sheet.Circles2d.AddByCenterRadius(sc[0], sc[1], rSheet);
                        try { c2.Style.LinearColor = 0x0000FF; c2.Style.Width = 0.00018; } catch { }
                        pcdCircleObj = c2;
                    }
                }
            } finally {
                if (!string.IsNullOrEmpty(StyleName)) ApplySheetStyle(dft, sheet, StyleName);
                else if (!string.IsNullOrEmpty(prevStyle)) SetActiveStyle(dft, prevStyle);
            }
            if (pcdCircleObj == null) return false;

            // 标出分度圆直径（如 Ø80）
            S.Dimension dim = null;
            try {
                if (nativeBhc) {
                    dim = dims.AddRadialDiameter(pcdCircleObj);
                } else {
                    dim = dims.AddRadialDiameter(pcdCircleObj);
                    // 2D 纸面圆按 1:1 读数，非 1:1 视图必须覆写为真实模型分度圆直径
                    double vScale = 1.0; try { vScale = v.ScaleFactor; } catch { }
                    if (Math.Abs(vScale - 1.0) > 1e-4) {
                        dim.PrefixString = "%DI" + pcd.DiameterMm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        dim.DisplayType = S.DimDispTypeConstants.igDimDisplayTypeBlank;
                    }
                }
                EnsureStyle(dim, StyleName);
                PlaceAndGuardCallout(dim, textPos, () => { try { dim.TerminatorPosition = true; } catch { } });
                Created++;
                return true;
            } catch (Exception ex) {
                if (dim != null) try { dim.Delete(); } catch { }
                Log.Write("DrawingPcdDim", ex);
                // 兜底用引线标注写 ØPCD
                if (pcd.Holes[0].Tag != null) {
                    return Note(v, pcd.Holes[0], pcd.Holes[0].Cx, pcd.Holes[0].Cy,
                        "分度圆 %DI" + pcd.DiameterMm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), textPos) != null;
                }
                return false;
            }
        }

        // 车床件在水平主视图/剖视图上直接标某段外径 / 内径（两条对称水平线间距离 + %DI 前缀），按层向外排开不重叠。
        // 含断裂/旋转视图防越界护栏：若线性尺寸因视图断裂/旋转飞出图框或高度爆炸，自动删掉并平滑回退为干净引线标注。
        public bool DiameterSpan(D.DrawingView v, DwgEdge top, DwgEdge bot, bool rightSide, double gapPaper, double scale, double[] cbox, string fitClass){
            if (top == null || bot == null || top.Tag == null || bot.Tag == null) return false;
            S.Dimension d = null;
            bool isBroken = false;
            try { isBroken = v.DisplayBreakLinesInBrokenState && v.BreakLinePairs.Count > 0; } catch { }
            try {
                double pickX = rightSide ? Math.Max(Math.Max(top.X1, top.X2), Math.Max(bot.X1, bot.X2))
                                         : Math.Min(Math.Min(top.X1, top.X2), Math.Min(bot.X1, bot.X2));
                var pt = ToSheet(v, pickX, top.Y1);
                var pb = ToSheet(v, pickX, bot.Y1);
                d = dims.AddDistanceBetweenObjects(Ref(v, top.Tag), pt[0], pt[1], 0, false, Ref(v, bot.Tag), pb[0], pb[1], 0, false);
                EnsureStyle(d, StyleName);
                d.SetOrientation(S.DimensionOrientationConstants.igOrientationVertical);
                d.PrefixString = "%DI";
                double targetX = rightSide ? (cbox[2] + gapPaper) : (cbox[0] - gapPaper);
                double edgeDist = rightSide ? (targetX - Math.Max(pt[0], pb[0])) : (Math.Min(pt[0], pb[0]) - targetX);
                double want = isBroken ? gapPaper : edgeDist;
                if (want < 0.005) want = 0.0065;
                double maxTrack = Math.Min(0.085, Math.Max(0.048, Math.Abs(edgeDist) + 0.018));
                PlaceLinearOutside(d, want, cbox, targetX, false, !rightSide, maxTrack);
                if (!IsDimensionWithinSheet(d, cbox, false)) {
                    // 断裂/旋转视图上天工线性垂直尺寸偶尔会把延伸线甩出图框（如传动轴01 y1=333mm）：立刻删掉改用引线标注
                    double diaMm = Math.Round(Math.Abs(top.Y1 - bot.Y1) * 1000.0, 2);
                    try { d.Delete(); } catch { }
                    d = null;
                    double midX = (Math.Min(bot.X1, bot.X2) + Math.Max(bot.X1, bot.X2)) * 0.5;
                    var mp = ToSheet(v, midX, bot.Y1);
                    double ax = Math.Max(cbox[0] + 0.004, Math.Min(cbox[2] - 0.004, mp[0]));
                    double ey = Math.Max(0.055, cbox[1] - 0.010 - gapPaper * 0.5);
                    double pull = Math.Max(0.010, Math.Abs(mp[1] - ey) * 0.50);
                    double[] tp = new[] { rightSide ? Math.Max(cbox[2] + 0.008, ax + pull) : Math.Max(0.016, ax - pull), ey };
                    string label = "%DI" + diaMm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(fitClass) ? "" : " " + fitClass);
                    return Note(v, bot, midX, bot.Y1, label, tp) != null;
                }
                if (!string.IsNullOrEmpty(fitClass)) ApplyFitClass(d, fitClass, d.Value * 1000.0);
                ApplyLinearTerminator(d, scale);
                LastCallout = d;
                if (UnbrokenTempMode) tempLinearDims.Add(d);
                Created++; Occupy(d);
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingDiameterSpan", e);
                return false;
            }
        }

        // 车床轴中部的窄卡簧槽/退刀槽直径引线标注（如 2×Ø38）：从槽底水平边向下引出至视图下方空白区，
        // 统一经 Note 执行钝角折点与左右方向校准（避免长延伸线横穿整根轴身、避免文字钻入引线锐角）；支持传入已换算到断裂后纸面坐标的箭头点 anchorSheet。
        public bool UndercutDiameterCallout(D.DrawingView v, DwgEdge botEdge, double diaMm, int count, double[] textPos, double[] anchorSheet = null){
            if (botEdge == null || botEdge.Tag == null) return false;
            string pre = count > 1 ? (count + "×") : "";
            string label = pre + "%DI" + diaMm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            double midX = (Math.Min(botEdge.X1, botEdge.X2) + Math.Max(botEdge.X1, botEdge.X2)) * 0.5;
            return Note(v, botEdge, midX, botEdge.Y1, label, textPos, anchorSheet) != null;
        }

        // 断裂视图恢复断裂态后仅复核展开期新建的线性/直径尺寸是否严守图框边界（绝不误删坐标基准 0 导致整条坐标链级联消失）
        public int AuditBrokenSheetBounds(){
            int removed = 0;
            try {
                double sw = Space != null ? Space.SheetW : 0.420;
                double sh = Space != null ? Space.SheetH : 0.297;
                for (int i = tempLinearDims.Count - 1; i >= 0; i--) {
                    var d = tempLinearDims[i];
                    try {
                        double x0, y0, x1, y1; d.Range(out x0, out y0, out x1, out y1);
                        if (Math.Abs(x1 - x0) < 1e-6 && Math.Abs(y1 - y0) < 1e-6) continue;
                        if (x0 < 0.002 || y0 < 0.036 || x1 > sw - 0.002 || y1 > sh - 0.002) {
                            d.Delete();
                            removed++;
                            if (Created > 0) Created--;
                        }
                    } catch { }
                }
                tempLinearDims.Clear();
            } catch { }
            return removed;
        }

        // 车床件轴向阶梯式线性尺寸（支持多层级联外推，Layer 0 贴近轮廓、Layer 1 标总长）
        public bool LinearBetween(D.DrawingView v, DwgTarget a, DwgTarget b, bool horizontal, bool lowSide, double gapPaper, double scale, double[] cbox){
            if (a == null || b == null || a.Edge == null || b.Edge == null || a.Edge.Tag == null || b.Edge.Tag == null) return false;
            S.Dimension d = null;
            try {
                var pa = ToSheet(v, a.X, a.Y);
                var pb = ToSheet(v, b.X, b.Y);
                d = dims.AddDistanceBetweenObjects(
                    Ref(v, a.Edge.Tag), pa[0], pa[1], 0, a.KeyPoint,
                    Ref(v, b.Edge.Tag), pb[0], pb[1], 0, b.KeyPoint);
                EnsureStyle(d, StyleName);
                double expected = Math.Abs(b.Coord - a.Coord);
                if (!TryAlignLinearMeasurement(d, horizontal, expected, !a.KeyPoint && !b.KeyPoint)) {
                    try { d.Delete(); } catch { }
                    d = null;
                    if (!a.KeyPoint || !b.KeyPoint) {
                        d = dims.AddDistanceBetweenObjects(
                            Ref(v, a.Edge.Tag), pa[0], pa[1], 0, true,
                            Ref(v, b.Edge.Tag), pb[0], pb[1], 0, true);
                        EnsureStyle(d, StyleName);
                        if (!TryAlignLinearMeasurement(d, horizontal, expected, false)) {
                            try { d.Delete(); } catch { }
                            return false;
                        }
                    } else {
                        return false;
                    }
                }
                double targetCoord = horizontal
                    ? (lowSide ? cbox[1] - gapPaper : cbox[3] + gapPaper)
                    : (lowSide ? cbox[0] - gapPaper : cbox[2] + gapPaper);
                double want;
                if (horizontal) want = lowSide ? Math.Min(pa[1], pb[1]) - targetCoord : targetCoord - Math.Max(pa[1], pb[1]);
                else want = lowSide ? Math.Min(pa[0], pb[0]) - targetCoord : targetCoord - Math.Max(pa[0], pb[0]);
                if (want < 0.005) want = 0.007;
                PlaceLinearOutside(d, want, cbox, targetCoord, horizontal, lowSide);
                if (!IsDimensionWithinSheet(d, cbox, horizontal)) {
                    try { d.Delete(); } catch { }
                    return false;
                }
                ApplyLinearTerminator(d, scale);
                if (UnbrokenTempMode) tempLinearDims.Add(d);
                Created++; Occupy(d);
                return true;
            } catch (Exception e) {
                if (d != null) try { d.Delete(); } catch { }
                Log.Write("DrawingLinearBetween", e);
                return false;
            }
        }

        // ---- Wave 2 新增原语：孔表孔号气泡（A1/A2...）与规范孔表（Tables.Add） ----

        // 在多孔视图的每个孔旁挂紧贴的短引线孔号（如 A1 / B2），按 8 方向避让已放孔号防止叠字
        public bool HoleTag(D.DrawingView v, DwgEdge circle, string tag, double[] viewCenterSheet, List<double[]> usedTagPts){
            if (circle == null || circle.Tag == null || string.IsNullOrEmpty(tag)) return false;
            try {
                var cs = ToSheet(v, circle.Cx, circle.Cy);
                var rs = ToSheet(v, circle.Cx + circle.R, circle.Cy);
                double rPaper = Math.Abs(rs[0] - cs[0]);
                double dist = Math.Max(0.0046, rPaper + 0.0032);
                double prefX = (viewCenterSheet != null && cs[0] < viewCenterSheet[0]) ? -1.0 : 1.0;
                double prefY = (viewCenterSheet != null && cs[1] < viewCenterSheet[1]) ? -1.0 : 1.0;
                double[,] dirs = {
                    { prefX, prefY }, { prefX, -prefY }, { -prefX, prefY }, { -prefX, -prefY },
                    { prefX, 0 }, { 0, prefY }, { -prefX, 0 }, { 0, -prefY }
                };
                double bestX = cs[0] + prefX * dist * 0.707, bestY = cs[1] + prefY * dist * 0.707;
                double bestAng = Math.Atan2(prefY, prefX);
                double bestScore = double.MaxValue;
                for (int k = 0; k < 8; k++) {
                    double dx = dirs[k, 0], dy = dirs[k, 1];
                    double norm = Math.Sqrt(dx * dx + dy * dy);
                    double ux = dx / norm, uy = dy / norm;
                    double tx = cs[0] + ux * dist, ty = cs[1] + uy * dist;
                    double score = k * 0.0004;
                    if (usedTagPts != null) {
                        foreach (var u in usedTagPts) {
                            double d2 = Math.Sqrt((tx - u[0]) * (tx - u[0]) + (ty - u[1]) * (ty - u[1]));
                            if (d2 < 0.0055) score += (0.0055 - d2) * 20.0;
                        }
                    }
                    if (score < bestScore) { bestScore = score; bestX = tx; bestY = ty; bestAng = Math.Atan2(uy, ux); }
                }
                double ax = circle.Cx + circle.R * Math.Cos(bestAng);
                double ay = circle.Cy + circle.R * Math.Sin(bestAng);
                var p = ToSheet(v, ax, ay);
                var b = ((S.Balloons)sheet.Balloons).AddByTerminator(Ref(v, circle.Tag), p[0], p[1], 0, false);
                EnsureStyle(b, StyleName);
                try { b.Callout = 1; } catch { }
                b.BalloonText = tag;
                try { b.AddVertex(bestX, bestY, 0); } catch { }
                if (usedTagPts != null) usedTagPts.Add(new[] { bestX, bestY });
                Created++;
                return true;
            } catch (Exception e) {
                Failed++;
                Log.Write("DrawingHoleTag", e);
                return false;
            }
        }

        // 用天工原生 Tables.Add 在指定页生成紧凑规范孔表（列：编号 | X(mm) | Y(mm) | 规格 [| 形位公差]）；
        // 若分栏内含定位销孔（IsPinHole=true），自动扩展第 5 列「形位公差」并在对应销孔行规格旁居中写入原生同轴度形位公差框（◎|Ø0.03|A）。
        public bool HoleTable(D.DraftDocument dft, D.Sheet targetSheet, double originX, double originY, IList<HoleTableRow> rows, double maxHeightM){
            if (dft == null || targetSheet == null || rows == null || rows.Count == 0) return false;
            try {
                try { targetSheet.Activate(); } catch { }
                double totalW, maxH;
                var chunks = DrawingWave2Rules.PlanHoleTableChunks(rows, maxHeightM, out totalW, out maxH);
                if (chunks.Count == 0) return false;

                double xPos = originX;
                const double chunkGap = 0.005;
                foreach (var ch in chunks) {
                    int numCols = ch.HasPinHole ? 5 : 4;
                    string[] headers = ch.HasPinHole
                        ? new[] { "编号", "X(mm)", "Y(mm)", "规格", "形位公差" }
                        : new[] { "编号", "X(mm)", "Y(mm)", "规格" };
                    var tbl = dft.Tables.Add();
                    try { tbl.ShowColumnHeader = false; } catch { }
                    try { tbl.HeaderFixedRowHeight = ch.HeaderH; } catch { }
                    try { tbl.DataFixedRowHeight = ch.RowH; } catch { }

                    var cols = tbl.Columns;
                    while (cols.Count < numCols) cols.Add(cols.Count, true);
                    for (int c = 1; c <= numCols; c++) {
                        try { cols.Item(c).Width = ch.ColWidths[c - 1]; } catch { }
                    }
                    var tRows = tbl.Rows;
                    while (tRows.Count < ch.Count + 1) tRows.Add(tRows.Count, true);
                    for (int c = 1; c <= numCols; c++) {
                        try { tbl.Cell[1, c].value = headers[c - 1]; } catch { }
                    }
                    for (int i = 0; i < ch.Count; i++) {
                        var hr = rows[ch.Offset + i];
                        int rr = i + 2;
                        try { tbl.Cell[rr, 1].value = hr.Tag; } catch { }
                        try { tbl.Cell[rr, 2].value = hr.Xmm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); } catch { }
                        try { tbl.Cell[rr, 3].value = hr.Ymm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); } catch { }
                        try { tbl.Cell[rr, 4].value = hr.SpecText; } catch { }
                        if (numCols >= 5) {
                            try { tbl.Cell[rr, 5].value = ""; } catch { }
                        }
                    }
                    tbl.SetOrigin(xPos, originY);
                    tbl.Update();
                    Created++;

                    // 在第 5 列「形位公差」单元格正中心写入销孔同轴度形位公差框（实测 FCF.Add(cx,cy,0) 严格居中锚定）
                    if (ch.HasPinHole && numCols >= 5) {
                        var actW = new double[numCols];
                        for (int c = 1; c <= numCols; c++) {
                            double cw = ch.ColWidths[c - 1];
                            try { double r = cols.Item(c).Width; if (r > 1e-4) cw = r; } catch { }
                            actW[c - 1] = cw;
                        }
                        var actH = new double[ch.Count + 1];
                        for (int r = 1; r <= ch.Count + 1; r++) {
                            double rh = r == 1 ? ch.HeaderH : ch.RowH;
                            try { double rv = tRows.Item(r).RowHeight; if (rv > 1e-4) rh = rv; } catch { }
                            actH[r - 1] = rh;
                        }
                        double gdtCenterX = xPos + actW[0] + actW[1] + actW[2] + actW[3] + actW[4] * 0.5;
                        double yCursor = originY - actH[0];
                        var fcfs = (S.FeatureControlFrames)targetSheet.FeatureControlFrames;
                        for (int i = 0; i < ch.Count; i++) {
                            double rh = actH[i + 1];
                            double rowCy = yCursor - rh * 0.5;
                            var hr = rows[ch.Offset + i];
                            if (hr.IsPinHole && !string.IsNullOrEmpty(hr.GdtFrame)) {
                                try {
                                    var f = fcfs.Add(gdtCenterX, rowCy, 0);
                                    EnsureStyle(f, StyleName);
                                    f.PrimaryFrame = hr.GdtFrame;
                                    Created++;
                                } catch (Exception fx) { Log.Write("DrawingHoleTableGdt", fx); }
                            }
                            yCursor -= rh;
                        }
                    }

                    xPos += ch.Width + chunkGap;
                }
                return true;
            } catch (Exception e) {
                Failed++;
                Notes.Add("多孔表生成失败：" + e.Message);
                Log.Write("DrawingHoleTable", e);
                return false;
            }
        }

        // 焊接件标准「焊高对照表」（来源：my-cad-standards/03-结构做法库/焊接件-焊高对照与工艺要求.md）
        // 紧凑 2 列 × 6 行（总宽 42mm、总高 ~28mm），originX/originY 为表格左上角图纸坐标（米）。
        public bool WeldHeightTable(D.DraftDocument dft, D.Sheet targetSheet, double originX, double originY){
            if (dft == null || targetSheet == null) return false;
            try {
                try { targetSheet.Activate(); } catch { }
                var rows = DrawingStandardsRules.WeldHeightTableRows;
                const double colW1 = 0.023, colW2 = 0.023;
                const double hdrH = 0.0054, rowH = 0.0051;
                var tbl = dft.Tables.Add();
                try { tbl.ShowColumnHeader = false; } catch { }
                try { tbl.HeaderFixedRowHeight = hdrH; } catch { }
                try { tbl.DataFixedRowHeight = rowH; } catch { }

                var cols = tbl.Columns;
                while (cols.Count < 2) cols.Add(cols.Count, true);
                try { cols.Item(1).Width = colW1; } catch { }
                try { cols.Item(2).Width = colW2; } catch { }

                var tRows = tbl.Rows;
                while (tRows.Count < rows.Length + 1) tRows.Add(tRows.Count, true);
                try { tbl.Cell[1, 1].value = "板厚(mm)"; } catch { }
                try { tbl.Cell[1, 2].value = "焊高K(mm)"; } catch { }
                for (int i = 0; i < rows.Length; i++) {
                    try { tbl.Cell[i + 2, 1].value = rows[i][0]; } catch { }
                    try { tbl.Cell[i + 2, 2].value = rows[i][1]; } catch { }
                }
                tbl.SetOrigin(originX, originY);
                tbl.Update();
                Created++;
                double totalH = hdrH + rows.Length * rowH;
                if (Space != null) Space.Add(originX - 0.002, originY - totalH - 0.002, originX + colW1 + colW2 + 0.002, originY + 0.002);
                return true;
            } catch (Exception e) {
                Log.Write("DrawingWeldHeightTable", e);
                return false;
            }
        }

        // 通用公差带写入（支持完整 ISO 286 优先配合：孔 H7/H8/J7/G7 与轴 k6/g6/h6/js6/m6/f6/f7/f8/e8，偏差严格 3 位小数）
        public bool ApplyFitClass(S.Dimension d, string fitClass, double diameterMm){
            if (d == null || string.IsNullOrEmpty(fitClass)) return false;
            try {
                bool isHole = char.IsUpper(fitClass[0]);
                d.UseStandardLimitAndFitTolerance = true;
                if (isHole) d.HoleClassString = fitClass; else d.ShaftClassString = fitClass;
                d.PrimaryToleranceSymbol = fitClass;
                d.DisplayType = S.DimDispTypeConstants.igDimDisplayTypeClassPlusMinus;
                EnforceTolDecimal3(d);
                string up = ""; try { up = d.PrimaryUpperTolerance ?? ""; } catch { }
                if (up.Length == 0) {
                    double u, l;
                    if (DrawingTolerance.Iso286Deviation(fitClass, diameterMm, out u, out l)) {
                        d.UseStandardLimitAndFitTolerance = false;
                        d.PrimaryUpperTolerance = DrawingTolerance.FormatLimitDeviation3(u);
                        d.PrimaryLowerTolerance = DrawingTolerance.FormatLimitDeviation3(l);
                    }
                }
                return true;
            } catch (Exception e) { Log.Write("DrawingApplyFitClass", e); return false; }
        }

        // 挂基准符号（如 A / B）到视图某条边线上
        public bool Datum(D.DrawingView v, DwgEdge edge, double px, double py, double[] textPos, string letter){
            if (edge == null || edge.Tag == null || string.IsNullOrEmpty(letter)) return false;
            try {
                var p = ToSheet(v, px, py);
                var df = ((S.DatumFrames)sheet.DatumFrames).AddByTerminator(Ref(v, edge.Tag), p[0], p[1], 0, false);
                EnsureStyle(df, StyleName);
                df.Datum = letter;
                if (textPos != null) try { df.AddVertex(textPos[0], textPos[1], 0); } catch { }
                Created++; Occupy(df);
                return true;
            } catch (Exception e) { Log.Write("DrawingDatum", e); return false; }
        }

        public static void EnsureStyle(S.DatumFrame df, string styleName){
            if (df == null || string.IsNullOrEmpty(styleName)) return;
            try {
                var st = df.Style;
                if (st != null && !string.Equals(st.Name, styleName, StringComparison.Ordinal)) st.Name = styleName;
            } catch { }
        }

        // 挂带引线的形位公差框（如平行度 %PR%VB0.03%VBA、垂直度 %PP%VB0.03%VBA、平面度 %FL%VB0.02、同轴度 %CO%VB%DI0.02%VBA）
        public bool FcfOnEdge(D.DrawingView v, DwgEdge edge, double px, double py, double[] textPos, string frameCode){
            if (edge == null || edge.Tag == null || string.IsNullOrEmpty(frameCode)) return false;
            try {
                var p = ToSheet(v, px, py);
                var f = ((S.FeatureControlFrames)sheet.FeatureControlFrames).AddByTerminator(Ref(v, edge.Tag), p[0], p[1], 0, false);
                EnsureStyle(f, StyleName);
                f.PrimaryFrame = frameCode;
                if (textPos != null) try { f.AddVertex(textPos[0], textPos[1], 0); } catch { }
                Created++; Occupy(f);
                return true;
            } catch (Exception e) { Log.Write("DrawingFcfOnEdge", e); return false; }
        }
    }
}
