using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TianGongCadSuite {
    // 车间特色特征识别纯逻辑：
    //   1. 圆周均布孔（PCD 分度圆）：≥3 孔共圆且按等角/对称圆周分布，去除坐标串里的小数 XY，改标分度圆 ØPCD + 均布；
    //   2. 腰孔（长圆孔）：成对同半径半圆弧 + 两条平行切线，坐标串留中心点，另标槽宽×总长；
    //   3. 斜面角度：非 45° 小倒角的长斜线（或对称锥尖双斜线），配对相邻参考边标角度尺寸。
    // 不依赖 CAD / WinForms，全部由纯逻辑测试覆盖。

    public sealed class PcdPattern {
        public double Cx, Cy;          // 分度圆圆心（视图坐标，米）
        public double Radius;          // 分度圆半径（视图坐标，米）
        public double DiameterMm { get { return Math.Round(Radius * 2000.0, 2); } }
        public bool FullEqualSpacing;  // 是否整圆等角均布（如 6×60° / 8×45°）
        public double StepAngleDeg;    // 相邻孔夹角（度）
        public double StartAngleDeg;   // 起始孔相对 +X 轴夹角（度，[0, 360)）
        public bool NeedsStartAngle;   // 起始角偏离 0°/90°/半步角时需要补标定位角度
        public DwgEdge CenterCircle;   // 同心外圆 / 内孔（若有，供原生 BoltHoleCircle 绑定圆心）
        public readonly List<DwgEdge> Holes = new List<DwgEdge>();
    }

    public sealed class SlotFeature {
        public double Cx, Cy;          // 腰孔中心（视图坐标，米）
        public double WidthMm;         // 槽宽 = 2R（毫米）
        public double CenterDistMm;    // 两半圆弧圆心距（毫米）
        public double TotalLengthMm;   // 总长 = CenterDist + Width（毫米）
        public double AngleDeg;        // 槽长轴与水平夹角（[0, 180)）
        public DwgEdge Arc1, Arc2;
        public DwgEdge Arc1Extra, Arc2Extra;
        public DwgEdge Line1, Line2;
    }

    public sealed class SlotGroup {
        public readonly List<SlotFeature> Slots = new List<SlotFeature>();
        public SlotFeature Leader;
        public double WidthMm, TotalLengthMm, CenterDistMm;
        public int Count { get { return Slots.Count; } }
        public string CalloutText(bool through, double depthMm){
            string pre = Count > 1 ? Count + "×" : "";
            string w = Math.Round(WidthMm, 2).ToString("0.##", CultureInfo.InvariantCulture);
            string l = Math.Round(TotalLengthMm, 2).ToString("0.##", CultureInfo.InvariantCulture);
            string tail = through ? " 贯通" : (depthMm > 0.05 ? "%DP" + Math.Round(depthMm, 2).ToString("0.##", CultureInfo.InvariantCulture) : "");
            return pre + "腰孔 " + w + "×" + l + tail;
        }
    }

    public sealed class AngleFeature {
        public DwgEdge Edge1;
        public DwgEdge Edge2;          // 相邻基准边，或对称锥面的另一条斜线
        public double AngleDeg;        // 实测角度（度）
        public bool IsIncludedCone;    // 是否两条对称斜线的夹角（如定位销锥尖 67.4°）
        public double VertexX, VertexY;// 交点（视图坐标）
    }

    // 开口槽（含一端半圆弧槽底的 U 型开口腰槽，以及平底/带底角小圆角的矩形开口槽，如垫片边缘 2-32 / 23 / 32 / 平底槽）
    public sealed class OpenSlotFeature {
        public double Cx, Cy;          // 槽底半圆圆心或平底中点（视图坐标，米）
        public double WidthMm;         // 槽宽（毫米）
        public double WallLengthMm;    // 槽壁长度（毫米）
        public double DepthMm;         // 槽总深（毫米）
        public double AngleDeg;        // 槽开口方向角（度）
        public double MouthX1, MouthY1;// Line1 槽口端（远离槽底）
        public double MouthX2, MouthY2;// Line2 槽口端（远离槽底）
        public bool IsFlatBottom;      // 是否平底矩形开口槽
        public DwgEdge Arc, Arc2;      // 半圆槽底（若被圆柱接缝拆为两段 90° 弧则同时记录 Arc 与 Arc2）
        public DwgEdge FloorLine;      // 平底槽底直线
        public DwgEdge FilletArc1, FilletArc2;
        public DwgEdge ChamferLine1, ChamferLine2; // 45° 底角倒角直线
        public DwgEdge Line1, Line2;
    }

    public sealed class OpenSlotGroup {
        public readonly List<OpenSlotFeature> Slots = new List<OpenSlotFeature>();
        public OpenSlotFeature Leader;
        public double WidthMm;
        public int Count { get { return Slots.Count; } }
    }

    public static class DrawingFeatureRules {
        const double Tol = 5e-5; // 0.05mm

        // ---- 1. 圆周均布孔（PCD）识别 ----
        // 避免误杀矩形板四角安装孔：
        //   · N >= 5 或 N == 3：只要共圆等角一律按 PCD 标；
        //   · N == 4：仅当视图里存在与 (Cx,Cy) 同心的大圆（如圆形法兰/轴承座外圆），或者 4 孔呈正交菱形（0°/90°/180°/270°）而非轴对齐矩形时才按 PCD 标。
        public static PcdPattern TryDetectPcd(HoleGroup group, IList<DwgEdge> allEdges){
            if (group == null || group.Circles == null || group.Circles.Count < 3) return null;
            var cs = group.Circles;
            int n = cs.Count;

            // 收集候选圆心：1) 同视图内半径大于孔组的大圆圆心；2) 孔组质心；3) 前 3 个不共线孔的外心
            var candidates = new List<KeyValuePair<double[], DwgEdge>>();
            if (allEdges != null) {
                var bigCircles = allEdges.Where(e => e.Kind == DwgKind.Circle && e.R > group.DiameterMm * 0.0005 + 0.002)
                    .OrderByDescending(e => e.R).ToList();
                foreach (var bc in bigCircles) {
                    if (!candidates.Any(c => Math.Abs(c.Key[0] - bc.Cx) < Tol && Math.Abs(c.Key[1] - bc.Cy) < Tol))
                        candidates.Add(new KeyValuePair<double[], DwgEdge>(new[] { bc.Cx, bc.Cy }, bc));
                }
            }
            double avgX = cs.Average(c => c.Cx), avgY = cs.Average(c => c.Cy);
            candidates.Add(new KeyValuePair<double[], DwgEdge>(new[] { avgX, avgY }, null));
            double ccx, ccy;
            if (Circumcenter(cs[0].Cx, cs[0].Cy, cs[1].Cx, cs[1].Cy, cs[2].Cx, cs[2].Cy, out ccx, out ccy)) {
                candidates.Add(new KeyValuePair<double[], DwgEdge>(new[] { ccx, ccy }, null));
            }

            foreach (var cand in candidates) {
                double cx = cand.Key[0], cy = cand.Key[1];
                double rSum = 0;
                var rs = new double[n];
                for (int i = 0; i < n; i++) {
                    rs[i] = Math.Sqrt((cs[i].Cx - cx) * (cs[i].Cx - cx) + (cs[i].Cy - cy) * (cs[i].Cy - cy));
                    rSum += rs[i];
                }
                double pcdR = rSum / n;
                if (pcdR < 0.004) continue; // 分度圆直径至少 ≥ 8mm
                bool onCircle = true;
                for (int i = 0; i < n; i++) {
                    if (Math.Abs(rs[i] - pcdR) > Math.Max(Tol, pcdR * 0.002)) { onCircle = false; break; }
                }
                if (!onCircle) continue;

                // 计算各孔极角并排序
                var angs = new List<double>();
                for (int i = 0; i < n; i++) {
                    double a = Math.Atan2(cs[i].Cy - cy, cs[i].Cx - cx) * 180.0 / Math.PI;
                    if (a < 0) a += 360.0;
                    angs.Add(a);
                }
                angs.Sort();

                double fullStep = 360.0 / n;
                bool fullEq = true;
                for (int i = 0; i < n; i++) {
                    double next = (i + 1 < n) ? angs[i + 1] : angs[0] + 360.0;
                    if (Math.Abs((next - angs[i]) - fullStep) > 0.6) { fullEq = false; break; }
                }
                if (!fullEq) continue;

                // 针对 N == 4 严格排除矩形板四角孔（四角在 45°/135°/225°/315° 且无同心圆外轮廓的板件仍用 XY 坐标更清晰）
                if (n == 4) {
                    bool axisAlignedDiamond = Math.Abs(angs[0]) < 1.0 || Math.Abs(angs[0] - 90.0) < 1.0;
                    bool hasConcentricOuter = HasConcentricCircularOutline(cx, cy, pcdR, allEdges);
                    if (!hasConcentricOuter && !axisAlignedDiamond) continue;
                }

                // 判断起始角是否落在常规正交或对称半步角上（0° / 90° / fullStep/2）
                double a0 = angs[0];
                double rem90 = a0 % 90.0;
                bool onAxis = rem90 < 0.6 || Math.Abs(rem90 - 90.0) < 0.6;
                bool onHalfStep = Math.Abs(a0 - fullStep / 2.0) < 0.6 || Math.Abs((a0 % fullStep) - fullStep / 2.0) < 0.6;

                var p = new PcdPattern {
                    Cx = cx, Cy = cy, Radius = pcdR,
                    FullEqualSpacing = true,
                    StepAngleDeg = Math.Round(fullStep, 2),
                    StartAngleDeg = Math.Round(a0, 2),
                    NeedsStartAngle = !(onAxis || onHalfStep),
                    CenterCircle = cand.Value
                };
                p.Holes.AddRange(cs);
                return p;
            }
            return null;
        }

        // 检查 (cx,cy) 处是否存在比 pcdR 更大的同心圆或同心大圆弧（圆形法兰 / 轴肩特征）
        static bool HasConcentricCircularOutline(double cx, double cy, double pcdR, IList<DwgEdge> edges){
            if (edges == null) return false;
            foreach (var e in edges) {
                if (e.Kind == DwgKind.Line) continue;
                if (Math.Abs(e.Cx - cx) > Tol * 2 || Math.Abs(e.Cy - cy) > Tol * 2) continue;
                if (e.Kind == DwgKind.Circle && e.R > pcdR + 0.001) return true;
                if (e.Kind == DwgKind.Arc && Math.Abs(e.Sweep) >= Math.PI - 0.1 && e.R > pcdR + 0.001) return true;
            }
            return false;
        }

        static bool Circumcenter(double x1, double y1, double x2, double y2, double x3, double y3, out double cx, out double cy){
            cx = 0; cy = 0;
            double d = 2.0 * (x1 * (y2 - y3) + x2 * (y3 - y1) + x3 * (y1 - y2));
            if (Math.Abs(d) < 1e-12) return false;
            double u1 = x1 * x1 + y1 * y1, u2 = x2 * x2 + y2 * y2, u3 = x3 * x3 + y3 * y3;
            cx = (u1 * (y2 - y3) + u2 * (y3 - y1) + u3 * (y1 - y2)) / d;
            cy = (u1 * (x3 - x2) + u2 * (x1 - x3) + u3 * (x2 - x1)) / d;
            return true;
        }

        sealed class SemiArcCandidate {
            public DwgEdge Synthetic;
            public DwgEdge Primary;
            public DwgEdge Secondary;
        }

        // 收集有效半圆弧：既包含单段 |Sweep|≈π 半圆弧，也自动合并被 Parasolid 圆柱接缝拆成两段相邻共圆弧（如两段 90° 弧）的槽底半圆
        static List<SemiArcCandidate> CollectSemicircleArcs(IList<DwgEdge> edges, HashSet<DwgEdge> usedArcs, double maxRadiusM){
            var list = new List<SemiArcCandidate>();
            if (edges == null) return list;
            var consumed = new HashSet<DwgEdge>();
            foreach (var e in edges) {
                if (e == null || e.Kind != DwgKind.Arc) continue;
                if (usedArcs != null && usedArcs.Contains(e)) continue;
                if (e.R < 0.0008 || e.R > maxRadiusM) continue;
                if (Math.Abs(Math.Abs(e.Sweep) - Math.PI) < 0.12) {
                    list.Add(new SemiArcCandidate { Synthetic = e, Primary = e, Secondary = null });
                    consumed.Add(e);
                }
            }
            var partials = edges.Where(e => e != null && e.Kind == DwgKind.Arc && !consumed.Contains(e)
                && (usedArcs == null || !usedArcs.Contains(e))
                && e.R >= 0.0008 && e.R <= maxRadiusM
                && Math.Abs(e.Sweep) >= 0.25 && Math.Abs(e.Sweep) < Math.PI - 0.12).ToList();
            var usedPart = new bool[partials.Count];
            for (int i = 0; i < partials.Count; i++) {
                if (usedPart[i]) continue;
                var a = partials[i];
                for (int j = i + 1; j < partials.Count; j++) {
                    if (usedPart[j]) continue;
                    var b = partials[j];
                    if (Math.Abs(a.Cx - b.Cx) > Tol * 2 || Math.Abs(a.Cy - b.Cy) > Tol * 2 || Math.Abs(a.R - b.R) > Tol) continue;
                    double sumSweep = Math.Abs(a.Sweep) + Math.Abs(b.Sweep);
                    if (Math.Abs(sumSweep - Math.PI) >= 0.14) continue;
                    double[,] pa = { { a.X1, a.Y1 }, { a.X2, a.Y2 } };
                    double[,] pb = { { b.X1, b.Y1 }, { b.X2, b.Y2 } };
                    int hitA = -1, hitB = -1;
                    for (int ia = 0; ia < 2; ia++) {
                        for (int ib = 0; ib < 2; ib++) {
                            if (Math.Abs(pa[ia, 0] - pb[ib, 0]) <= Tol * 2.5 && Math.Abs(pa[ia, 1] - pb[ib, 1]) <= Tol * 2.5) {
                                hitA = ia; hitB = ib; break;
                            }
                        }
                        if (hitA >= 0) break;
                    }
                    if (hitA < 0) continue;
                    double ox1 = pa[1 - hitA, 0], oy1 = pa[1 - hitA, 1];
                    double ox2 = pb[1 - hitB, 0], oy2 = pb[1 - hitB, 1];
                    double chord = Math.Sqrt((ox2 - ox1) * (ox2 - ox1) + (oy2 - oy1) * (oy2 - oy1));
                    if (Math.Abs(chord - 2.0 * a.R) > Math.Max(Tol * 4, a.R * 0.08)) continue;
                    double jx = pa[hitA, 0], jy = pa[hitA, 1];
                    double cross = (jx - ox1) * (oy2 - oy1) - (jy - oy1) * (ox2 - ox1);
                    double synSweep = cross < 0 ? Math.PI : -Math.PI;
                    var syn = new DwgEdge {
                        Kind = DwgKind.Arc,
                        Cx = (a.Cx + b.Cx) * 0.5,
                        Cy = (a.Cy + b.Cy) * 0.5,
                        R = (a.R + b.R) * 0.5,
                        Sweep = synSweep,
                        X1 = ox1, Y1 = oy1,
                        X2 = ox2, Y2 = oy2,
                        Tag = a.Tag ?? b.Tag
                    };
                    list.Add(new SemiArcCandidate { Synthetic = syn, Primary = a, Secondary = b });
                    usedPart[i] = true;
                    usedPart[j] = true;
                    break;
                }
            }
            return list;
        }

        // ---- 2. 腰孔（长圆孔）识别与分组 ----
        public static List<SlotGroup> FindSlots(IList<DwgEdge> edges){
            var result = new List<SlotGroup>();
            if (edges == null || edges.Count == 0) return result;
            var semiCands = CollectSemicircleArcs(edges, null, 0.060);
            if (semiCands.Count < 2) return result;
            var semiArcs = semiCands.Select(c => c.Synthetic).ToList();

            var lines = edges.Where(e => e.Kind == DwgKind.Line).ToList();
            var used = new bool[semiArcs.Count];
            var rawSlots = new List<SlotFeature>();

            for (int i = 0; i < semiArcs.Count; i++) {
                if (used[i]) continue;
                var a = semiArcs[i];
                for (int j = i + 1; j < semiArcs.Count; j++) {
                    if (used[j]) continue;
                    var b = semiArcs[j];
                    if (Math.Abs(a.R - b.R) > Tol) continue;
                    double dx = b.Cx - a.Cx, dy = b.Cy - a.Cy;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 0.0005 || dist > 0.300) continue;
                    double ux = dx / dist, uy = dy / dist;
                    double nx = -uy, ny = ux; // 垂直于槽轴方向
                    double midX = (a.Cx + b.Cx) / 2.0, midY = (a.Cy + b.Cy) / 2.0;

                    // 查找两条平行切线（距离槽轴各为 ±R，长度接近 dist）
                    DwgEdge lPlus = null, lMinus = null;
                    foreach (var l in lines) {
                        if (Math.Abs(l.Length - dist) > Math.Max(Tol * 4, dist * 0.03)) continue;
                        double ldx = l.X2 - l.X1, ldy = l.Y2 - l.Y1;
                        double ll = Math.Sqrt(ldx * ldx + ldy * ldy);
                        if (ll < 1e-7) continue;
                        double dot = Math.Abs((ldx / ll) * ux + (ldy / ll) * uy);
                        if (dot < 0.999) continue;
                        double lmx = (l.X1 + l.X2) / 2.0 - midX, lmy = (l.Y1 + l.Y2) / 2.0 - midY;
                        double along = Math.Abs(lmx * ux + lmy * uy);
                        double perp = lmx * nx + lmy * ny;
                        if (along > Tol * 4) continue;
                        if (Math.Abs(perp - a.R) <= Tol * 3) lPlus = l;
                        else if (Math.Abs(perp + a.R) <= Tol * 3) lMinus = l;
                    }
                    if (lPlus == null || lMinus == null) continue;
                    // 验证两端半圆弧的端点是否确实开口朝向对方（防止把两个背靠背 U 槽误合成腰孔）
                    var ma = DrawingPlan.ArcMidpoint(a);
                    var mb = DrawingPlan.ArcMidpoint(b);
                    double da = (ma[0] - a.Cx) * ux + (ma[1] - a.Cy) * uy;
                    double db = (mb[0] - b.Cx) * ux + (mb[1] - b.Cy) * uy;
                    if (da > 0 || db < 0) continue; // a 的弧顶应朝 -u，b 的弧顶应朝 +u

                    used[i] = true; used[j] = true;
                    double ang = Math.Atan2(uy, ux) * 180.0 / Math.PI;
                    if (ang < 0) ang += 180.0;
                    if (ang >= 180.0) ang -= 180.0;
                    rawSlots.Add(new SlotFeature {
                        Cx = midX, Cy = midY,
                        WidthMm = Math.Round(a.R * 2000.0, 2),
                        CenterDistMm = Math.Round(dist * 1000.0, 2),
                        TotalLengthMm = Math.Round((dist + 2.0 * a.R) * 1000.0, 2),
                        AngleDeg = Math.Round(ang, 1),
                        Arc1 = semiCands[i].Primary, Arc2 = semiCands[j].Primary,
                        Arc1Extra = semiCands[i].Secondary, Arc2Extra = semiCands[j].Secondary,
                        Line1 = lPlus, Line2 = lMinus
                    });
                    break;
                }
            }

            // 按 (WidthMm, TotalLengthMm) 归组
            foreach (var s in rawSlots) {
                var grp = result.FirstOrDefault(g =>
                    Math.Abs(g.WidthMm - s.WidthMm) < 0.05 && Math.Abs(g.TotalLengthMm - s.TotalLengthMm) < 0.05);
                if (grp == null) {
                    grp = new SlotGroup { WidthMm = s.WidthMm, TotalLengthMm = s.TotalLengthMm, CenterDistMm = s.CenterDistMm, Leader = s };
                    result.Add(grp);
                }
                grp.Slots.Add(s);
            }
            foreach (var g in result) {
                g.Leader = g.Slots.OrderByDescending(s => s.Cx + s.Cy).First();
            }
            return result;
        }

        // ---- 2.5 开口 U 型槽识别与分组（解决垫片/卡板边缘开口槽漏标槽宽 2-32 / 23 / 32） ----
        // 严格拓扑校验：
        //   1. 半圆槽底弧（|Sweep|≈π，且未被封闭腰孔占用）两端各相切连接一条同向平行直壁；
        //   2. 槽口两端无封闭横边直连；
        //   3. 从槽底弧顶向零件内部（背离槽口方向）发射射线必须命中零件实体其它边界，确保是凹入零件的开口槽而非销子/舌片外凸圆头。
        public static List<OpenSlotGroup> FindOpenSlots(IList<DwgEdge> edges, IList<SlotGroup> closedSlots = null){
            var result = new List<OpenSlotGroup>();
            if (edges == null || edges.Count < 3) return result;
            var usedArcs = new HashSet<DwgEdge>();
            if (closedSlots != null) {
                foreach (var g in closedSlots) {
                    if (g == null || g.Slots == null) continue;
                    foreach (var s in g.Slots) {
                        if (s.Arc1 != null) usedArcs.Add(s.Arc1);
                        if (s.Arc2 != null) usedArcs.Add(s.Arc2);
                        if (s.Arc1Extra != null) usedArcs.Add(s.Arc1Extra);
                        if (s.Arc2Extra != null) usedArcs.Add(s.Arc2Extra);
                    }
                }
            }

            var semiCands = CollectSemicircleArcs(edges, usedArcs, 0.080);
            var lines = edges.Where(e => e != null && e.Kind == DwgKind.Line && e.Length >= 0.0015).ToList();
            var rawSlots = new List<OpenSlotFeature>();
            var usedWalls = new HashSet<DwgEdge>();

            foreach (var cand in semiCands) {
                var a = cand.Synthetic;
                // 去重重合投影半圆弧
                if (rawSlots.Any(rs => !rs.IsFlatBottom && Math.Abs(rs.Cx - a.Cx) <= Tol * 2 && Math.Abs(rs.Cy - a.Cy) <= Tol * 2 && Math.Abs(rs.WidthMm - a.R * 2000.0) <= 0.1))
                    continue;

                double chordX = a.X2 - a.X1, chordY = a.Y2 - a.Y1;
                double chordLen = Math.Sqrt(chordX * chordX + chordY * chordY);
                if (chordLen < a.R * 1.5) continue;
                double cux = chordX / chordLen, cuy = chordY / chordLen;

                // 直接由半圆两端连接的平行相切槽壁确定开口方向（不依赖 DVArc2d.SweepAngle 在旋转视图中可能反号的 180° 弧顶方向）
                var cands1 = new List<Tuple<DwgEdge, double, double, double, double>>();
                var cands2 = new List<Tuple<DwgEdge, double, double, double, double>>();
                foreach (var l in lines) {
                    double fx, fy;
                    if (MatchEndpoint(l, a.X1, a.Y1, Tol * 2.5, out fx, out fy)) {
                        double vx = fx - a.X1, vy = fy - a.Y1;
                        double vl = Math.Sqrt(vx * vx + vy * vy);
                        if (vl >= 0.0015 && Math.Abs((vx / vl) * cux + (vy / vl) * cuy) <= 0.08) {
                            cands1.Add(Tuple.Create(l, fx, fy, vx / vl, vy / vl));
                        }
                    }
                    if (MatchEndpoint(l, a.X2, a.Y2, Tol * 2.5, out fx, out fy)) {
                        double vx = fx - a.X2, vy = fy - a.Y2;
                        double vl = Math.Sqrt(vx * vx + vy * vy);
                        if (vl >= 0.0015 && Math.Abs((vx / vl) * cux + (vy / vl) * cuy) <= 0.08) {
                            cands2.Add(Tuple.Create(l, fx, fy, vx / vl, vy / vl));
                        }
                    }
                }
                if (cands1.Count == 0 || cands2.Count == 0) continue;

                DwgEdge l1 = null, l2 = null;
                double o1x = 0, o1y = 0, o2x = 0, o2y = 0, openX = 0, openY = 0;
                double bestLenSum = -1;
                foreach (var c1 in cands1) {
                    foreach (var c2 in cands2) {
                        if (ReferenceEquals(c1.Item1, c2.Item1)) continue;
                        if (c1.Item4 * c2.Item4 + c1.Item5 * c2.Item5 < 0.996) continue;
                        double ox = (c1.Item4 + c2.Item4) * 0.5, oy = (c1.Item5 + c2.Item5) * 0.5;
                        double ol = Math.Sqrt(ox * ox + oy * oy);
                        if (ol < 0.9) continue;
                        ox /= ol; oy /= ol;
                        double mux = -ox, muy = -oy;

                        bool mouthClosed = edges.Any(e => e != null && !ReferenceEquals(e, cand.Primary) && !ReferenceEquals(e, cand.Secondary)
                            && !ReferenceEquals(e, c1.Item1) && !ReferenceEquals(e, c2.Item1)
                            && ConnectsPoints(e, c1.Item2, c1.Item3, c2.Item2, c2.Item3, Tol * 3.0));
                        if (mouthClosed) continue;

                        double bx = a.Cx + mux * a.R, by = a.Cy + muy * a.R;
                        if (!RayHitsOtherEdge(bx + mux * 1e-4, by + muy * 1e-4, mux, muy, edges, cand.Primary, c1.Item1, c2.Item1, cand.Secondary)) continue;

                        double sumL = c1.Item1.Length + c2.Item1.Length;
                        if (sumL > bestLenSum) {
                            bestLenSum = sumL;
                            l1 = c1.Item1; o1x = c1.Item2; o1y = c1.Item3;
                            l2 = c2.Item1; o2x = c2.Item2; o2y = c2.Item3;
                            openX = ox; openY = oy;
                        }
                    }
                }
                if (l1 == null || l2 == null) continue;

                double ang = Math.Atan2(openY, openX) * 180.0 / Math.PI;
                if (ang < 0) ang += 360.0;
                double wallMm = Math.Round(Math.Min(l1.Length, l2.Length) * 1000.0, 2);
                rawSlots.Add(new OpenSlotFeature {
                    Cx = a.Cx, Cy = a.Cy,
                    WidthMm = Math.Round(a.R * 2000.0, 2),
                    WallLengthMm = wallMm,
                    DepthMm = Math.Round(wallMm + a.R * 1000.0, 2),
                    AngleDeg = Math.Round(ang, 1),
                    MouthX1 = o1x, MouthY1 = o1y,
                    MouthX2 = o2x, MouthY2 = o2y,
                    IsFlatBottom = false,
                    Arc = cand.Primary, Arc2 = cand.Secondary,
                    Line1 = l1, Line2 = l2
                });
                usedWalls.Add(l1);
                usedWalls.Add(l2);
            }

            // 步骤 B：识别平底（或带对称底角小圆角）矩形开口槽（正交或斜边开口均可，三向射线校验杜绝把外凸方舌误判为槽）
            FindFlatBottomOpenSlots(edges, lines, usedArcs, usedWalls, rawSlots);

            foreach (var s in rawSlots) {
                var grp = result.FirstOrDefault(g => Math.Abs(g.WidthMm - s.WidthMm) < 0.05);
                if (grp == null) {
                    grp = new OpenSlotGroup { WidthMm = s.WidthMm, Leader = s };
                    result.Add(grp);
                }
                grp.Slots.Add(s);
            }
            foreach (var g in result) {
                g.Leader = g.Slots.OrderByDescending(s => s.Cy - s.Cx * 0.15).First();
            }
            return result;
        }

        static bool MatchEndpoint(DwgEdge line, double px, double py, double tol, out double farX, out double farY){
            if (Math.Abs(line.X1 - px) <= tol && Math.Abs(line.Y1 - py) <= tol) {
                farX = line.X2; farY = line.Y2; return true;
            }
            if (Math.Abs(line.X2 - px) <= tol && Math.Abs(line.Y2 - py) <= tol) {
                farX = line.X1; farY = line.Y1; return true;
            }
            farX = 0; farY = 0; return false;
        }

        static bool ConnectsPoints(DwgEdge e, double x1, double y1, double x2, double y2, double tol){
            if (e.Kind == DwgKind.Circle) return false;
            bool fwd = Math.Abs(e.X1 - x1) <= tol && Math.Abs(e.Y1 - y1) <= tol && Math.Abs(e.X2 - x2) <= tol && Math.Abs(e.Y2 - y2) <= tol;
            if (fwd) return true;
            bool rev = Math.Abs(e.X1 - x2) <= tol && Math.Abs(e.Y1 - y2) <= tol && Math.Abs(e.X2 - x1) <= tol && Math.Abs(e.Y2 - y1) <= tol;
            return rev;
        }

        static void FindFlatBottomOpenSlots(IList<DwgEdge> edges, List<DwgEdge> lines, HashSet<DwgEdge> usedArcs,
            HashSet<DwgEdge> usedWalls, List<OpenSlotFeature> rawSlots){
            if (edges == null || lines == null || lines.Count < 3) return;
            var box = DrawingPlan.Box(edges);
            double maxPartSpan = Math.Max(box[2] - box[0], box[3] - box[1]);
            if (maxPartSpan < 0.008) return;
            var cornerArcs = edges.Where(e => e != null && e.Kind == DwgKind.Arc && (usedArcs == null || !usedArcs.Contains(e))
                && Math.Abs(Math.Abs(e.Sweep) - Math.PI * 0.5) < 0.14 && e.R >= 0.0003 && e.R <= 0.025).ToList();

            foreach (var floor in lines) {
                if (usedWalls.Contains(floor) || floor.Length < 0.0012 || floor.Length > 0.120) continue;
                double fdx = floor.X2 - floor.X1, fdy = floor.Y2 - floor.Y1;
                double fl = Math.Sqrt(fdx * fdx + fdy * fdy);
                if (fl < 0.0012) continue;
                double fux = fdx / fl, fuy = fdy / fl;

                // 收集槽底两端直连、经 90° 底角圆角过渡或经 45° 底角倒角过渡的垂直槽壁候选
                var side1 = CollectPerpWallsAtFloorEnd(floor.X1, floor.Y1, fux, fuy, -fux, -fuy, floor, lines, cornerArcs, usedWalls);
                var side2 = CollectPerpWallsAtFloorEnd(floor.X2, floor.Y2, fux, fuy, fux, fuy, floor, lines, cornerArcs, usedWalls);
                if (side1.Count == 0 || side2.Count == 0) continue;

                DwgEdge bestL1 = null, bestL2 = null, bestFa1 = null, bestFa2 = null, bestCh1 = null, bestCh2 = null;
                double bO1x = 0, bO1y = 0, bO2x = 0, bO2y = 0, bOpenX = 0, bOpenY = 0, bWidthM = 0, bDepthM = 0;
                double bestScore = -1;

                foreach (var c1 in side1) {
                    foreach (var c2 in side2) {
                        if (ReferenceEquals(c1.Wall, c2.Wall)) continue;
                        if (c1.Chamfer != null && (ReferenceEquals(c1.Chamfer, c2.Chamfer) || ReferenceEquals(c1.Chamfer, c2.Wall) || ReferenceEquals(c2.Chamfer, c1.Wall))) continue;
                        if (c1.Ux * c2.Ux + c1.Uy * c2.Uy < 0.996) continue;
                        // 底角过渡类型（直角 / 圆角 / 45° 倒角）与尺寸必须左右对称一致
                        if ((c1.Fillet == null) != (c2.Fillet == null)) continue;
                        if ((c1.Chamfer == null) != (c2.Chamfer == null)) continue;
                        if (Math.Abs(c1.CornerSetbackM - c2.CornerSetbackM) > Math.Max(Tol * 2.5, c1.CornerSetbackM * 0.14)) continue;

                        double ox = (c1.Ux + c2.Ux) * 0.5, oy = (c1.Uy + c2.Uy) * 0.5;
                        double ol = Math.Sqrt(ox * ox + oy * oy);
                        if (ol < 0.95) continue;
                        ox /= ol; oy /= ol;
                        double nx = -oy, ny = ox; // 垂直于槽开口方向（横向跨槽方向）

                        double mid1x = (c1.Wall.X1 + c1.Wall.X2) * 0.5, mid1y = (c1.Wall.Y1 + c1.Wall.Y2) * 0.5;
                        double mid2x = (c2.Wall.X1 + c2.Wall.X2) * 0.5, mid2y = (c2.Wall.Y1 + c2.Wall.Y2) * 0.5;
                        double signedW = (mid2x - mid1x) * nx + (mid2y - mid1y) * ny;
                        double widthM = Math.Abs(signedW);
                        if (widthM < 0.0020 || widthM > 0.120 || widthM > maxPartSpan * 0.78) continue;

                        // 槽壁长度比：兼容垫片/筋板 30°~65° 斜外边开口（两侧平行槽壁长度差 |L1-L2| = W·tanα ≤ 2.15W + 2mm）
                        double minWLen = Math.Min(c1.Wall.Length, c2.Wall.Length);
                        double maxWLen = Math.Max(c1.Wall.Length, c2.Wall.Length);
                        if (minWLen < 0.0018) continue;
                        if (minWLen < maxWLen * 0.45 && (maxWLen - minWLen) > widthM * 2.15 + 0.002) continue;

                        double setbackM = c1.CornerSetbackM;
                        if (setbackM > widthM * 0.38) continue;
                        double minDepthM = minWLen + setbackM;
                        double avgDepthM = 0.5 * (minWLen + maxWLen) + setbackM;
                        if (minDepthM < Math.Max(0.0018, widthM * 0.12) || avgDepthM < Math.Max(0.0022, widthM * 0.25)) continue;

                        // 槽口必须敞开（无任何边直连两槽口端点）
                        bool mouthClosed = edges.Any(e => e != null
                            && !ReferenceEquals(e, floor) && !ReferenceEquals(e, c1.Wall) && !ReferenceEquals(e, c2.Wall)
                            && ConnectsPoints(e, c1.MouthX, c1.MouthY, c2.MouthX, c2.MouthY, Tol * 3.0));
                        if (mouthClosed) continue;

                        // 三向射线凹槽实体校验：槽底背后有实体 + 左右两槽壁根部外侧均有实体（兼容斜角尖端，100% 区分凹入开口槽 vs 外凸矩形舌片/凸台）
                        double fmx = (floor.X1 + floor.X2) * 0.5, fmy = (floor.Y1 + floor.Y2) * 0.5;
                        if (!RayHitsOtherEdge(fmx - ox * 1e-4, fmy - oy * 1e-4, -ox, -oy, edges,
                            floor, c1.Wall, c2.Wall, c1.Fillet, c2.Fillet, c1.Chamfer, c2.Chamfer)) continue;
                        double sgn = signedW >= 0 ? 1.0 : -1.0;
                        double r1x = c1.BaseX + (c1.MouthX - c1.BaseX) * 0.25, r1y = c1.BaseY + (c1.MouthY - c1.BaseY) * 0.25;
                        double r2x = c2.BaseX + (c2.MouthX - c2.BaseX) * 0.25, r2y = c2.BaseY + (c2.MouthY - c2.BaseY) * 0.25;
                        if (!RayHitsOtherEdge(r1x - sgn * nx * 1e-4, r1y - sgn * ny * 1e-4, -sgn * nx, -sgn * ny, edges,
                            c1.Wall, floor, c2.Wall, c1.Fillet, c2.Fillet, c1.Chamfer, c2.Chamfer)) continue;
                        if (!RayHitsOtherEdge(r2x + sgn * nx * 1e-4, r2y + sgn * ny * 1e-4, sgn * nx, sgn * ny, edges,
                            c2.Wall, floor, c1.Wall, c1.Fillet, c2.Fillet, c1.Chamfer, c2.Chamfer)) continue;

                        double sc = c1.Wall.Length + c2.Wall.Length;
                        if (sc > bestScore) {
                            bestScore = sc;
                            // 令 Line1 始终指向较短槽壁，使 DepthMm 与 OpenSlotDepth 量取的 FloorLine→Mouth1 垂直槽深精确一致
                            FlatSlotWallCand first = c1.Wall.Length <= c2.Wall.Length ? c1 : c2;
                            FlatSlotWallCand second = ReferenceEquals(first, c1) ? c2 : c1;
                            bestL1 = first.Wall; bestL2 = second.Wall;
                            bestFa1 = first.Fillet; bestFa2 = second.Fillet;
                            bestCh1 = first.Chamfer; bestCh2 = second.Chamfer;
                            bO1x = first.MouthX; bO1y = first.MouthY;
                            bO2x = second.MouthX; bO2y = second.MouthY;
                            bOpenX = ox; bOpenY = oy;
                            bWidthM = widthM; bDepthM = minDepthM;
                        }
                    }
                }
                if (bestL1 == null || bestL2 == null) continue;
                if (rawSlots.Any(rs => (ReferenceEquals(rs.Line1, bestL1) && ReferenceEquals(rs.Line2, bestL2))
                    || (ReferenceEquals(rs.Line1, bestL2) && ReferenceEquals(rs.Line2, bestL1)))) continue;

                double ang = Math.Atan2(bOpenY, bOpenX) * 180.0 / Math.PI;
                if (ang < 0) ang += 360.0;
                rawSlots.Add(new OpenSlotFeature {
                    Cx = (floor.X1 + floor.X2) * 0.5,
                    Cy = (floor.Y1 + floor.Y2) * 0.5,
                    WidthMm = Math.Round(bWidthM * 1000.0, 2),
                    WallLengthMm = Math.Round(Math.Min(bestL1.Length, bestL2.Length) * 1000.0, 2),
                    DepthMm = Math.Round(bDepthM * 1000.0, 2),
                    AngleDeg = Math.Round(ang, 1),
                    MouthX1 = bO1x, MouthY1 = bO1y,
                    MouthX2 = bO2x, MouthY2 = bO2y,
                    IsFlatBottom = true,
                    FloorLine = floor,
                    FilletArc1 = bestFa1, FilletArc2 = bestFa2,
                    ChamferLine1 = bestCh1, ChamferLine2 = bestCh2,
                    Line1 = bestL1, Line2 = bestL2
                });
                usedWalls.Add(bestL1);
                usedWalls.Add(bestL2);
                usedWalls.Add(floor);
                if (bestCh1 != null) usedWalls.Add(bestCh1);
                if (bestCh2 != null) usedWalls.Add(bestCh2);
            }
        }

        sealed class FlatSlotWallCand {
            public DwgEdge Wall;
            public DwgEdge Fillet;
            public DwgEdge Chamfer;
            public double CornerSetbackM;
            public double BaseX, BaseY;
            public double MouthX, MouthY;
            public double Ux, Uy;
        }

        static List<FlatSlotWallCand> CollectPerpWallsAtFloorEnd(double px, double py, double fux, double fuy,
            double outFx, double outFy,
            DwgEdge floor, List<DwgEdge> lines, List<DwgEdge> cornerArcs, HashSet<DwgEdge> usedWalls){
            var res = new List<FlatSlotWallCand>();
            foreach (var l in lines) {
                if (ReferenceEquals(l, floor) || usedWalls.Contains(l)) continue;
                double fx, fy;
                if (MatchEndpoint(l, px, py, Tol * 2.5, out fx, out fy)) {
                    double vx = fx - px, vy = fy - py;
                    double vl = Math.Sqrt(vx * vx + vy * vy);
                    if (vl >= 0.0018 && Math.Abs((vx / vl) * fux + (vy / vl) * fuy) <= 0.06) {
                        res.Add(new FlatSlotWallCand {
                            Wall = l, Fillet = null, Chamfer = null, CornerSetbackM = 0.0,
                            BaseX = px, BaseY = py, MouthX = fx, MouthY = fy, Ux = vx / vl, Uy = vy / vl
                        });
                    }
                }
            }
            foreach (var ca in cornerArcs) {
                double ax, ay;
                if (!MatchArcEndpoint(ca, px, py, Tol * 2.5, out ax, out ay)) continue;
                double legF = (ax - px) * outFx + (ay - py) * outFy;
                if (legF < 0.0002) continue;
                foreach (var l in lines) {
                    if (ReferenceEquals(l, floor) || usedWalls.Contains(l)) continue;
                    double fx, fy;
                    if (MatchEndpoint(l, ax, ay, Tol * 2.5, out fx, out fy)) {
                        double vx = fx - ax, vy = fy - ay;
                        double vl = Math.Sqrt(vx * vx + vy * vy);
                        if (vl >= 0.0018 && Math.Abs((vx / vl) * fux + (vy / vl) * fuy) <= 0.06) {
                            double wux = vx / vl, wuy = vy / vl;
                            double legW = (ax - px) * wux + (ay - py) * wuy;
                            if (legW < 0.0002) continue;
                            res.Add(new FlatSlotWallCand {
                                Wall = l, Fillet = ca, Chamfer = null, CornerSetbackM = ca.R,
                                BaseX = ax, BaseY = ay, MouthX = fx, MouthY = fy, Ux = wux, Uy = wuy
                            });
                        }
                    }
                }
            }
            // 45° 底角倒角过渡（floor 端点 → 45° 倒角斜边 ch → 垂直槽壁 l）
            foreach (var ch in lines) {
                if (ReferenceEquals(ch, floor) || usedWalls.Contains(ch)) continue;
                if (ch.Length < 0.0004 || ch.Length > 0.022) continue;
                double ax, ay;
                if (!MatchEndpoint(ch, px, py, Tol * 2.5, out ax, out ay)) continue;
                double legF = (ax - px) * outFx + (ay - py) * outFy;
                if (legF < 0.00025) continue;
                foreach (var l in lines) {
                    if (ReferenceEquals(l, floor) || ReferenceEquals(l, ch) || usedWalls.Contains(l)) continue;
                    double fx, fy;
                    if (MatchEndpoint(l, ax, ay, Tol * 2.5, out fx, out fy)) {
                        double vx = fx - ax, vy = fy - ay;
                        double vl = Math.Sqrt(vx * vx + vy * vy);
                        if (vl >= 0.0018 && Math.Abs((vx / vl) * fux + (vy / vl) * fuy) <= 0.06) {
                            double wux = vx / vl, wuy = vy / vl;
                            double legW = (ax - px) * wux + (ay - py) * wuy;
                            if (legW < 0.00025) continue;
                            if (Math.Abs(legF - legW) > Math.Max(Tol * 2.5, Math.Max(legF, legW) * 0.14)) continue;
                            if (Math.Abs(Math.Sqrt(legF * legF + legW * legW) - ch.Length) > Tol * 2.5) continue;
                            res.Add(new FlatSlotWallCand {
                                Wall = l, Fillet = null, Chamfer = ch, CornerSetbackM = legW,
                                BaseX = ax, BaseY = ay, MouthX = fx, MouthY = fy, Ux = wux, Uy = wuy
                            });
                        }
                    }
                }
            }
            return res;
        }

        static bool MatchArcEndpoint(DwgEdge arc, double px, double py, double tol, out double farX, out double farY){
            if (Math.Abs(arc.X1 - px) <= tol && Math.Abs(arc.Y1 - py) <= tol) {
                farX = arc.X2; farY = arc.Y2; return true;
            }
            if (Math.Abs(arc.X2 - px) <= tol && Math.Abs(arc.Y2 - py) <= tol) {
                farX = arc.X1; farY = arc.Y1; return true;
            }
            farX = 0; farY = 0; return false;
        }

        static bool RayHitsOtherEdge(double ox, double oy, double dx, double dy, IList<DwgEdge> edges, params DwgEdge[] skipEdges){
            foreach (var e in edges) {
                if (e == null) continue;
                bool skip = false;
                if (skipEdges != null) {
                    for (int si = 0; si < skipEdges.Length; si++) {
                        if (ReferenceEquals(e, skipEdges[si])) { skip = true; break; }
                    }
                }
                if (skip) continue;
                if (e.Kind == DwgKind.Line) {
                    double sx = e.X2 - e.X1, sy = e.Y2 - e.Y1;
                    double denom = dx * sy - dy * sx;
                    if (Math.Abs(denom) < 1e-12) continue;
                    double rx = e.X1 - ox, ry = e.Y1 - oy;
                    double t = (rx * sy - ry * sx) / denom;
                    double u = (rx * dy - ry * dx) / denom;
                    if (t > 1e-5 && u >= -1e-5 && u <= 1.0 + 1e-5) return true;
                } else {
                    double ux = e.Cx - ox, uy = e.Cy - oy;
                    double proj = ux * dx + uy * dy;
                    double perp2 = ux * ux + uy * uy - proj * proj;
                    if (perp2 > e.R * e.R) continue;
                    double hc = Math.Sqrt(Math.Max(0.0, e.R * e.R - perp2));
                    double[] ts = { proj - hc, proj + hc };
                    for (int k = 0; k < 2; k++) {
                        if (ts[k] <= 1e-5) continue;
                        if (e.Kind == DwgKind.Circle) return true;
                        if (DrawingPlan.IsPointOnArc(e, ox + ts[k] * dx, oy + ts[k] * dy)) return true;
                    }
                }
            }
            return false;
        }

        // ---- 3. 斜面 / 锥面角度识别 ----
        // 找出视图里非水平、非竖直、且不是 45° 外角倒角（C0.1~C6 及外轮廓角 C6~C15）或开口槽平行槽壁的长斜线（长度 ≥ 4mm）：
        //   · 若存在两条长度近似相等、关于水平或竖直轴镜像对称且相交/延长相交的斜线（典型为定位销锥尖 67.4°、V 型块 90°/120°），
        //     合为一条对称夹角；
        //   · 否则配对共享端点的相邻水平/竖直边，标出斜面与基准边的锐角夹角（避开 45° 倒角）。
        // 判断单斜线角度是否已被视图水平/竖直坐标串完全约束（当斜边或其共线主斜外边上的两个不同端点均已在水平与竖直坐标链中时，ΔX 与 ΔY 已唯一锁死斜率，再标角度构成过约束）
        public static bool IsSingleSlantOverConstrained(AngleFeature af, IList<double> dimXs, IList<double> dimYs, double tol = 1.5e-4){
            return IsSingleSlantOverConstrained(af, null, dimXs, dimYs, tol);
        }

        public static bool IsSingleSlantOverConstrained(AngleFeature af, IList<DwgEdge> allEdges, IList<double> dimXs, IList<double> dimYs, double tol = 1.5e-4){
            if (af == null || af.IsIncludedCone || af.Edge1 == null) return false;
            DwgEdge s = af.Edge1;
            if (s.IsHorizontal || s.IsVertical) {
                s = af.Edge2;
                if (s == null || s.IsHorizontal || s.IsVertical) return false;
            }
            return IsSlantEdgeOverConstrained(s, allEdges, dimXs, dimYs, tol);
        }

        static bool IsSlantEdgeOverConstrained(DwgEdge s, IList<DwgEdge> allEdges, IList<double> dimXs, IList<double> dimYs, double tol){
            if (s == null || dimXs == null || dimXs.Count < 2 || dimYs == null || dimYs.Count < 2) return false;
            if (Math.Abs(s.X2 - s.X1) > tol && Math.Abs(s.Y2 - s.Y1) > tol
                && HasCoordNear(dimXs, s.X1, tol) && HasCoordNear(dimXs, s.X2, tol)
                && HasCoordNear(dimYs, s.Y1, tol) && HasCoordNear(dimYs, s.Y2, tol)) {
                return true;
            }
            if (allEdges == null || allEdges.Count < 2) return false;
            double sdx = s.X2 - s.X1, sdy = s.Y2 - s.Y1;
            double sl = Math.Sqrt(sdx * sdx + sdy * sdy);
            if (sl < 1e-6) return false;
            double ux = sdx / sl, uy = sdy / sl;
            var constrainedPts = new List<double[]>();
            for (int i = 0; i < allEdges.Count; i++) {
                var e = allEdges[i];
                if (e == null || e.Kind != DwgKind.Line || e.IsHorizontal || e.IsVertical) continue;
                double edx = e.X2 - e.X1, edy = e.Y2 - e.Y1;
                double el = Math.Sqrt(edx * edx + edy * edy);
                if (el < 0.0015) continue;
                if (Math.Abs(edx * uy - edy * ux) > Math.Max(Tol * 2.0, el * 0.006)) continue;
                double emx = (e.X1 + e.X2) * 0.5, emy = (e.Y1 + e.Y2) * 0.5;
                if (Math.Abs((emx - s.X1) * uy - (emy - s.Y1) * ux) > Tol * 2.5) continue;
                if (HasCoordNear(dimXs, e.X1, tol) && HasCoordNear(dimYs, e.Y1, tol)) constrainedPts.Add(new[] { e.X1, e.Y1 });
                if (HasCoordNear(dimXs, e.X2, tol) && HasCoordNear(dimYs, e.Y2, tol)) constrainedPts.Add(new[] { e.X2, e.Y2 });
            }
            for (int i = 0; i < constrainedPts.Count; i++) {
                for (int j = i + 1; j < constrainedPts.Count; j++) {
                    if (Math.Abs(constrainedPts[j][0] - constrainedPts[i][0]) > tol
                        && Math.Abs(constrainedPts[j][1] - constrainedPts[i][1]) > tol) {
                        return true;
                    }
                }
            }
            return false;
        }

        static bool HasCoordNear(IList<double> coords, double v, double tol){
            for (int i = 0; i < coords.Count; i++) {
                if (Math.Abs(coords[i] - v) <= tol) return true;
            }
            return false;
        }

        public static List<AngleFeature> FindAngles(IList<DwgEdge> edges, HashSet<DwgEdge> excludedSlants = null, IList<double> dimXs = null, IList<double> dimYs = null){
            var result = new List<AngleFeature>();
            if (edges == null || edges.Count < 2) return result;
            var box = DrawingPlan.Box(edges);
            var slants = new List<DwgEdge>();
            foreach (var e in edges) {
                if (e.Kind != DwgKind.Line || e.IsHorizontal || e.IsVertical) continue;
                if (excludedSlants != null && excludedSlants.Contains(e)) continue;
                // 排除 C0.1 ~ C6 及外轮廓角 C6 ~ C15 的 45° 倒角（已由倒角标注处理，避免把 4-C10 重标为 45°）
                if (DrawingPlan.IsChamferEdge(e, edges, box)) continue;
                if (e.Length < 0.004) continue;
                // 去重重合投影斜线
                double loX = Math.Min(e.X1, e.X2), hiX = Math.Max(e.X1, e.X2);
                double loY = Math.Min(e.Y1, e.Y2), hiY = Math.Max(e.Y1, e.Y2);
                if (slants.Any(o => Math.Abs(Math.Min(o.X1, o.X2) - loX) < Tol && Math.Abs(Math.Max(o.X1, o.X2) - hiX) < Tol
                    && Math.Abs(Math.Min(o.Y1, o.Y2) - loY) < Tol && Math.Abs(Math.Max(o.Y1, o.Y2) - hiY) < Tol)) continue;
                slants.Add(e);
            }
            if (slants.Count == 0) return result;

            var used = new bool[slants.Count];
            // 优先匹配对称双斜线（如锥尖夹角 67.4°、V 槽 90°）
            for (int i = 0; i < slants.Count; i++) {
                if (used[i]) continue;
                var a = slants[i];
                for (int j = i + 1; j < slants.Count; j++) {
                    if (used[j]) continue;
                    var b = slants[j];
                    if (Math.Abs(a.Length - b.Length) > Math.Max(0.0005, a.Length * 0.05)) continue;
                    double angA = LineSlopeDeg(a), angB = LineSlopeDeg(b);
                    // 关于水平轴或竖直轴镜像对称：angA + angB ≈ 180°
                    if (Math.Abs((angA + angB) - 180.0) > 1.0) continue;
                    double ix, iy;
                    if (!IntersectLines(a, b, out ix, out iy)) continue;
                    // 交点应落在两线段附近（允许锥尖有小圆角/平头截断，距离不超过两倍线长）
                    double da = DistToSegment(ix, iy, a), db = DistToSegment(ix, iy, b);
                    if (da > a.Length * 1.5 || db > b.Length * 1.5) continue;
                    // 若两对称斜线并未在真实锥尖相交（如平顶梯形垫片或平底槽两侧壁，da/db > 0.2mm），且两侧斜边四角均已由 XY 坐标链完全约束，则不再重复标虚拟交点夹角
                    if ((da > Tol * 4.0 || db > Tol * 4.0)
                        && IsSlantEdgeOverConstrained(a, edges, dimXs, dimYs, 1.5e-4)
                        && IsSlantEdgeOverConstrained(b, edges, dimXs, dimYs, 1.5e-4)) {
                        used[i] = true; used[j] = true;
                        break;
                    }
                    double included = AngleBetweenDirs(a, b, ix, iy);
                    if (included < 10.0 || included > 165.0) continue;
                    used[i] = true; used[j] = true;
                    result.Add(new AngleFeature { Edge1 = a, Edge2 = b, AngleDeg = Math.Round(included, 1), IsIncludedCone = true, VertexX = ix, VertexY = iy });
                    break;
                }
            }

            // 剩余单斜线：找共享端点的最长相邻正交边标夹角（相同角度+平行斜线只标代表一条）
            var ortho = edges.Where(e => e.Kind == DwgKind.Line && (e.IsHorizontal || e.IsVertical) && e.Length >= 0.003).ToList();
            var seenAngles = new List<double>();
            for (int i = 0; i < slants.Count; i++) {
                if (used[i]) continue;
                var s = slants[i];
                DwgEdge bestRef = null;
                double vx = 0, vy = 0;
                foreach (var o in ortho) {
                    double tx, ty;
                    if (!SharedEndpoint(s, o, out tx, out ty)) continue;
                    if (bestRef == null || o.Length > bestRef.Length) { bestRef = o; vx = tx; vy = ty; }
                }
                if (bestRef == null) continue;
                double deg = AngleBetweenDirs(s, bestRef, vx, vy);
                if (deg < 5.0 || deg > 175.0 || Math.Abs(deg - 90.0) < 0.5) continue;
                double acute = deg > 90.0 ? 180.0 - deg : deg;
                double rounded = Math.Round(acute, 1);
                var candAf = new AngleFeature { Edge1 = s, Edge2 = bestRef, AngleDeg = rounded, IsIncludedCone = false, VertexX = vx, VertexY = vy };
                if (IsSingleSlantOverConstrained(candAf, edges, dimXs, dimYs)) continue;
                if (seenAngles.Any(x => Math.Abs(x - rounded) < 0.2)) continue;
                seenAngles.Add(rounded);
                result.Add(candAf);
                if (result.Count >= 4) break; // 一张视图最多标 4 处角度防挤乱
            }
            return result;
        }

        static double LineSlopeDeg(DwgEdge l){
            double a = Math.Atan2(l.Y2 - l.Y1, l.X2 - l.X1) * 180.0 / Math.PI;
            while (a < 0) a += 180.0;
            while (a >= 180.0) a -= 180.0;
            return a;
        }

        static bool SharedEndpoint(DwgEdge a, DwgEdge b, out double x, out double y){
            double[,] pa = { { a.X1, a.Y1 }, { a.X2, a.Y2 } };
            double[,] pb = { { b.X1, b.Y1 }, { b.X2, b.Y2 } };
            for (int i = 0; i < 2; i++) {
                for (int j = 0; j < 2; j++) {
                    if (Math.Abs(pa[i, 0] - pb[j, 0]) <= Tol && Math.Abs(pa[i, 1] - pb[j, 1]) <= Tol) {
                        x = pa[i, 0]; y = pa[i, 1]; return true;
                    }
                }
            }
            x = 0; y = 0; return false;
        }

        static bool IntersectLines(DwgEdge a, DwgEdge b, out double ix, out double iy){
            ix = 0; iy = 0;
            double x1 = a.X1, y1 = a.Y1, x2 = a.X2, y2 = a.Y2;
            double x3 = b.X1, y3 = b.Y1, x4 = b.X2, y4 = b.Y2;
            double den = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
            if (Math.Abs(den) < 1e-12) return false;
            double n1 = x1 * y2 - y1 * x2, n2 = x3 * y4 - y3 * x4;
            ix = (n1 * (x3 - x4) - (x1 - x2) * n2) / den;
            iy = (n1 * (y3 - y4) - (y1 - y2) * n2) / den;
            return true;
        }

        static double DistToSegment(double px, double py, DwgEdge e){
            double dx = e.X2 - e.X1, dy = e.Y2 - e.Y1;
            double l2 = dx * dx + dy * dy;
            if (l2 < 1e-12) return Math.Sqrt((px - e.X1) * (px - e.X1) + (py - e.Y1) * (py - e.Y1));
            double t = Math.Max(0, Math.Min(1, ((px - e.X1) * dx + (py - e.Y1) * dy) / l2));
            double qx = e.X1 + t * dx, qy = e.Y1 + t * dy;
            return Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
        }

        static double AngleBetweenDirs(DwgEdge a, DwgEdge b, double vx, double vy){
            // 从交点 (vx, vy) 指向各自远离交点的一端
            double dax = ((a.X1 - vx) * (a.X1 - vx) + (a.Y1 - vy) * (a.Y1 - vy)) >= ((a.X2 - vx) * (a.X2 - vx) + (a.Y2 - vy) * (a.Y2 - vy))
                ? (a.X1 - vx) : (a.X2 - vx);
            double day = ((a.X1 - vx) * (a.X1 - vx) + (a.Y1 - vy) * (a.Y1 - vy)) >= ((a.X2 - vx) * (a.X2 - vx) + (a.Y2 - vy) * (a.Y2 - vy))
                ? (a.Y1 - vy) : (a.Y2 - vy);
            double dbx = ((b.X1 - vx) * (b.X1 - vx) + (b.Y1 - vy) * (b.Y1 - vy)) >= ((b.X2 - vx) * (b.X2 - vx) + (b.Y2 - vy) * (b.Y2 - vy))
                ? (b.X1 - vx) : (b.X2 - vx);
            double dby = ((b.X1 - vx) * (b.X1 - vx) + (b.Y1 - vy) * (b.Y1 - vy)) >= ((b.X2 - vx) * (b.X2 - vx) + (b.Y2 - vy) * (b.Y2 - vy))
                ? (b.Y1 - vy) : (b.Y2 - vy);
            double la = Math.Sqrt(dax * dax + day * day), lb = Math.Sqrt(dbx * dbx + dby * dby);
            if (la < 1e-9 || lb < 1e-9) return 0;
            double cos = Math.Max(-1.0, Math.Min(1.0, (dax * dbx + day * dby) / (la * lb)));
            return Math.Acos(cos) * 180.0 / Math.PI;
        }
    }
}
