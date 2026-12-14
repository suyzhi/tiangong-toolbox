using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TianGongCadSuite {
    public struct LineupCellAnchor {
        public int Col;       // 0-based
        public long ColOff;   // EMU
        public int Row;       // 0-based
        public long RowOff;   // EMU
    }

    public sealed class LineupCadCallout {
        public LineupLocationPoint Point;
        public string Side = "left";      // "left" or "right"
        public int ExcelRow;              // 1-based Excel row
        public int BomRow;                // 1-based row in LineUP第二版_BOM (0 = literal)
        public string Number = "";
        public string Description = "";
        public string Address = "";
        public string Tag = "";
        public bool HasArrow;
        // 页面坐标系下（以页面左上角为 0,0）的箭头端点（单位 EMU，供预览和锚点共用）
        public long StartX, StartY, EndX, EndY;
        public LineupCellAnchor FromAnchor, ToAnchor;
        public bool FlipH, FlipV;
    }

    public sealed class LineupCadPagePlan {
        public LineupCadPage Page;
        public int StartRow;              // 1-based 起始行（插图区域行）
        public int RowCount;              // 本页总行数（默认 41 = 3 行标题 + 38 行图区）
        public int DataStartRow;          // 1-based 数据与图区首行（StartRow + 3）
        public int DataEndRow;            // 1-based 数据与图区末行
        // 页面坐标系下图片位置（单位 EMU）
        public long ImageLeftEmu, ImageTopEmu, ImageWidthEmu, ImageHeightEmu;
        public long TotalWidthEmu, TotalHeightEmu;
        public LineupCellAnchor ImageFrom, ImageTo;
        public List<LineupCadCallout> Callouts = new List<LineupCadCallout>();
    }

    // 「LineUP第三版_CAD」12 列公司内部模板 V3.0 标准版式与无交叉箭头排布计算器
    // （纯逻辑，Excel OpenXML 导出与 WinForms 实时预览共用同一套几何；箭头方向严格为从图指向单元格）
    public static class LineupCadLayout {
        public const long EmuPerPx = 9525L;
        public const long EmuPerPt = 12700L;

        // 12 列（A..L）字符宽度（严格对齐公司内部模板 V3.0「LineUP第三版_CAD」）：
        // A:名称/描述  B:IO点位  C:SK编号 | D..I: 插图区域（6 列） | J:SK编号  K:IO点位  L:名称/描述
        public static readonly double[] ColWidths = {
            48.18, 34.64, 25.91,                      // A:名称/描述  B:IO点位  C:SK编号
            20.83, 20.83, 20.83, 20.83, 20.83, 35.22, // D..I: 插图区域（6 列）
            26.82, 33.03, 49.99                       // J:SK编号  K:IO点位  L:名称/描述
        };

        public const int ImageFirstCol = 3;    // D (0-based)
        public const int ImageLastColExcl = 9; // J (0-based, exclusive)
        public const double HeaderRow0Pt = 20.0;
        public const double HeaderRow1Pt = 20.0;
        public const double HeaderRow2Pt = 20.0;
        public const double DataRowPt = 20.0;  // 宋体 14pt，与模板 LineUP第三版_CAD 一致
        public const int DefaultDataRows = 38; // 3 + 38 = 41 行/页，单页清晰饱满

        public static long ColWidthEmu(int colIndex) {
            double w = colIndex >= 0 && colIndex < ColWidths.Length ? ColWidths[colIndex] : 9.0;
            // 标准 OOXML 96dpi 近似：字符宽 * 7 + 5 px
            long px = (long)Math.Floor(w * 7.0 + 5.0);
            return px * EmuPerPx;
        }

        public static long ColLeftEmu(int colIndex) {
            long x = 0;
            for (int i = 0; i < colIndex; i++) x += ColWidthEmu(i);
            return x;
        }

        public static long RowHeightEmu(int offsetInPage) {
            double pt = offsetInPage == 0 ? HeaderRow0Pt : offsetInPage == 1 ? HeaderRow1Pt : offsetInPage == 2 ? HeaderRow2Pt : DataRowPt;
            return (long)Math.Round(pt * EmuPerPt);
        }

        public static long RowTopEmu(int offsetInPage) {
            long y = 0;
            for (int i = 0; i < offsetInPage; i++) y += RowHeightEmu(i);
            return y;
        }

        public static LineupCellAnchor ToAnchor(long xEmu, long yEmuInPage, int pageStartRow1Based, int pageRowCount) {
            int col = 0;
            long remX = Math.Max(0, xEmu);
            while (col < ColWidths.Length - 1) {
                long cw = ColWidthEmu(col);
                if (remX < cw) break;
                remX -= cw;
                col++;
            }
            int rowOffIdx = 0;
            long remY = Math.Max(0, yEmuInPage);
            while (rowOffIdx < pageRowCount - 1) {
                long rh = RowHeightEmu(rowOffIdx);
                if (remY < rh) break;
                remY -= rh;
                rowOffIdx++;
            }
            return new LineupCellAnchor {
                Col = col,
                ColOff = remX,
                Row = (pageStartRow1Based - 1) + rowOffIdx,
                RowOff = remY
            };
        }

        static readonly Regex SensorSuffixRx = new Regex(@"^(.+?)([HWM][0-9]*)$", RegexOptions.IgnoreCase);

        sealed class PointCluster {
            public string Key = "";
            public double AnchorX;
            public double AnchorY;
            public bool IsOk;
            public string ForcedSide = "";
            public List<LineupLocationPoint> Members = new List<LineupLocationPoint>();
        }

        static string DetectParentCylinderNumber(LineupLocationPoint pt, IDictionary<string, LineupRecord> byId, IDictionary<string, LineupRecord> byNum) {
            if (pt == null) return "";
            var rec = ResolveRecord(pt, byId, byNum);
            string cat = rec != null ? LineupTableData.Category(rec.Category) : LineupTableData.Category(pt.Category);
            if (cat != "气缸传感器" && !string.Equals(pt.Method, "3d-parent-cylinder", StringComparison.OrdinalIgnoreCase)) return "";
            string num = (rec != null && !string.IsNullOrWhiteSpace(rec.Number)) ? rec.Number.Trim() : (pt.Number ?? "").Trim();
            if (num.Length == 0) return "";
            var m = SensorSuffixRx.Match(num);
            return m.Success ? m.Groups[1].Value.Trim().TrimEnd('-', '_').Trim() : "";
        }

        static List<PointCluster> BuildClusters(
            IList<LineupLocationPoint> pts,
            IDictionary<string, LineupRecord> byId,
            IDictionary<string, LineupRecord> byNum) {
            var clusters = new List<PointCluster>();
            if (pts == null || pts.Count == 0) return clusters;

            // 先索引本页所有已识别的气缸点（按编号）
            var cylClusterByNum = new Dictionary<string, PointCluster>(StringComparer.OrdinalIgnoreCase);
            var pointToCluster = new Dictionary<LineupLocationPoint, PointCluster>();

            foreach (var pt in pts) {
                if (pt == null) continue;
                var rec = ResolveRecord(pt, byId, byNum);
                string cat = rec != null ? LineupTableData.Category(rec.Category) : LineupTableData.Category(pt.Category);
                string num = (rec != null && !string.IsNullOrWhiteSpace(rec.Number)) ? rec.Number.Trim() : (pt.Number ?? "").Trim();
                if (cat == "气缸" && num.Length > 0 && pt.State == "ok" && !cylClusterByNum.ContainsKey(num)) {
                    var cl = new PointCluster {
                        Key = "CYL:" + num,
                        AnchorX = pt.X,
                        AnchorY = pt.Y,
                        IsOk = true,
                        ForcedSide = (pt.Side ?? "").Trim().ToLowerInvariant()
                    };
                    cl.Members.Add(pt);
                    cylClusterByNum[num] = cl;
                    pointToCluster[pt] = cl;
                    clusters.Add(cl);
                }
            }

            // 将与气缸同页且未手工指定冲突分栏的 H/W/M 传感器归入所属气缸簇，避免相邻两支气缸的磁开互相穿插导致红线交叉
            foreach (var pt in pts) {
                if (pt == null || pointToCluster.ContainsKey(pt)) continue;
                string side = (pt.Side ?? "").Trim().ToLowerInvariant();
                if (pt.State == "ok") {
                    string parentNum = DetectParentCylinderNumber(pt, byId, byNum);
                    PointCluster parentCl;
                    if (parentNum.Length > 0 && cylClusterByNum.TryGetValue(parentNum, out parentCl)
                        && (string.IsNullOrEmpty(side) || side == parentCl.ForcedSide)) {
                        parentCl.Members.Add(pt);
                        pointToCluster[pt] = parentCl;
                        continue;
                    }
                }
                var single = new PointCluster {
                    Key = "PT:" + (pt.Id ?? pt.Number ?? ""),
                    AnchorX = pt.X,
                    AnchorY = pt.Y,
                    IsOk = pt.State == "ok",
                    ForcedSide = side
                };
                single.Members.Add(pt);
                pointToCluster[pt] = single;
                clusters.Add(single);
            }
            return clusters;
        }

        public static LineupCadPagePlan Solve(
            LineupCadPage page,
            int pageStartRow1Based,
            IDictionary<string, LineupRecord> recordsById,
            IDictionary<string, LineupRecord> recordsByNum,
            IDictionary<string, int> bomRowByNum) {

            var pts = (page != null && page.Points != null) ? page.Points : new List<LineupLocationPoint>();
            var clusters = BuildClusters(pts, recordsById, recordsByNum);
            var leftClusters = new List<PointCluster>();
            var rightClusters = new List<PointCluster>();
            var centerClusters = new List<PointCluster>();
            var unresolvedClusters = new List<PointCluster>();

            int leftCount = 0, rightCount = 0;

            // 1. 按簇划分左右栏：尊重手工指定 Side；明确靠左(<0.42)/靠右(>0.58)直接归边；居中区(0.42..0.58)按 X 顺位从两端均衡分配，避免一侧拥挤且零交叉
            foreach (var cl in clusters) {
                if (cl.ForcedSide == "left") { leftClusters.Add(cl); leftCount += cl.Members.Count; }
                else if (cl.ForcedSide == "right") { rightClusters.Add(cl); rightCount += cl.Members.Count; }
                else if (!cl.IsOk) { unresolvedClusters.Add(cl); }
                else if (cl.AnchorX < 0.42) { leftClusters.Add(cl); leftCount += cl.Members.Count; }
                else if (cl.AnchorX > 0.58) { rightClusters.Add(cl); rightCount += cl.Members.Count; }
                else { centerClusters.Add(cl); }
            }

            centerClusters.Sort((a, b) => {
                int c = a.AnchorX.CompareTo(b.AnchorX);
                return c != 0 ? c : a.AnchorY.CompareTo(b.AnchorY);
            });
            int ciL = 0, ciR = centerClusters.Count - 1;
            while (ciL <= ciR) {
                if (leftCount < rightCount || (leftCount == rightCount && centerClusters[ciL].AnchorX < 0.5)) {
                    var cl = centerClusters[ciL++];
                    leftClusters.Add(cl);
                    leftCount += cl.Members.Count;
                } else {
                    var cl = centerClusters[ciR--];
                    rightClusters.Add(cl);
                    rightCount += cl.Members.Count;
                }
            }
            foreach (var cl in unresolvedClusters) {
                if (leftCount <= rightCount) { leftClusters.Add(cl); leftCount += cl.Members.Count; }
                else { rightClusters.Add(cl); rightCount += cl.Members.Count; }
            }

            // 若单侧仍严重超出默认行数（38）而另一侧有富余，仅把未手工锁定的最居中簇均衡过去
            if (Math.Max(leftCount, rightCount) > DefaultDataRows && Math.Min(leftCount, rightCount) < DefaultDataRows) {
                if (leftCount > rightCount) RebalanceClusters(leftClusters, rightClusters, true);
                else RebalanceClusters(rightClusters, leftClusters, false);
            }

            leftCount = leftClusters.Sum(c => c.Members.Count);
            rightCount = rightClusters.Sum(c => c.Members.Count);
            int dataRows = Math.Max(DefaultDataRows, Math.Max(leftCount, rightCount) + 2);
            int totalRows = 3 + dataRows;

            // 2. 计算图片在 D..I × DataRows 区域内等比居中矩形
            long areaLeft = ColLeftEmu(ImageFirstCol);
            long areaRight = ColLeftEmu(ImageLastColExcl);
            long areaTop = RowTopEmu(3);
            long areaBot = RowTopEmu(totalRows);
            long padX = 18 * EmuPerPx;
            long padY = 14 * EmuPerPx;
            long availW = Math.Max(EmuPerPx * 40, (areaRight - areaLeft) - padX * 2);
            long availH = Math.Max(EmuPerPx * 40, (areaBot - areaTop) - padY * 2);

            double srcW = (page != null && page.Width > 0) ? page.Width : 1600.0;
            double srcH = (page != null && page.Height > 0) ? page.Height : 1000.0;
            double scale = Math.Min(availW / srcW, availH / srcH);
            long imgW = (long)Math.Round(srcW * scale);
            long imgH = (long)Math.Round(srcH * scale);
            long imgL = areaLeft + padX + (availW - imgW) / 2;
            long imgT = areaTop + padY + (availH - imgH) / 2;

            var plan = new LineupCadPagePlan {
                Page = page,
                StartRow = pageStartRow1Based,
                RowCount = totalRows,
                DataStartRow = pageStartRow1Based + 3,
                DataEndRow = pageStartRow1Based + totalRows - 1,
                ImageLeftEmu = imgL,
                ImageTopEmu = imgT,
                ImageWidthEmu = imgW,
                ImageHeightEmu = imgH,
                TotalWidthEmu = ColLeftEmu(ColWidths.Length),
                TotalHeightEmu = RowTopEmu(totalRows),
                ImageFrom = ToAnchor(imgL, imgT, pageStartRow1Based, totalRows),
                ImageTo = ToAnchor(imgL + imgW, imgT + imgH, pageStartRow1Based, totalRows)
            };

            // 3. 左右两侧各自按簇 Y 坐标升序排序（簇内按 H/缸/W 顺序紧邻排列），做无交叉单调行分配
            LayoutSide(plan, leftClusters, "left", recordsById, recordsByNum, bomRowByNum);
            LayoutSide(plan, rightClusters, "right", recordsById, recordsByNum, bomRowByNum);
            return plan;
        }

        static void RebalanceClusters(List<PointCluster> heavy, List<PointCluster> light, bool heavyIsLeft) {
            while (heavy.Sum(c => c.Members.Count) > DefaultDataRows && light.Sum(c => c.Members.Count) < DefaultDataRows) {
                PointCluster candidate = null;
                foreach (var c in heavy) {
                    if (!string.IsNullOrEmpty(c.ForcedSide)) continue;
                    if (candidate == null) candidate = c;
                    else if (heavyIsLeft ? c.AnchorX > candidate.AnchorX : c.AnchorX < candidate.AnchorX) candidate = c;
                }
                if (candidate == null) break;
                heavy.Remove(candidate);
                light.Add(candidate);
            }
        }

        static void LayoutSide(
            LineupCadPagePlan plan,
            List<PointCluster> clusters,
            string side,
            IDictionary<string, LineupRecord> recordsById,
            IDictionary<string, LineupRecord> recordsByNum,
            IDictionary<string, int> bomRowByNum) {

            if (clusters.Count == 0) return;

            // 稳定排序：已识别簇按主锚点 Y 升序（同 Y 按靠近边缘优先），簇内各成员按自身 Y 升序紧邻排列，杜绝不同气缸磁开交叉
            var orderedClusters = clusters
                .OrderBy(c => c.IsOk ? 0 : 1)
                .ThenBy(c => c.IsOk ? c.AnchorY : 2.0)
                .ThenBy(c => side == "left" ? c.AnchorX : -c.AnchorX)
                .ToList();

            var ordered = new List<LineupLocationPoint>();
            var clusterRanges = new List<int[]>(orderedClusters.Count); // [startIdx, count]
            foreach (var cl in orderedClusters) {
                int startIdx = ordered.Count;
                foreach (var m in cl.Members.OrderBy(p => p.State == "ok" ? p.Y : 2.0).ThenBy(p => p.Number ?? "", StringComparer.OrdinalIgnoreCase)) {
                    ordered.Add(m);
                }
                clusterRanges.Add(new[] { startIdx, ordered.Count - startIdx });
            }

            int n = ordered.Count;
            int minRow = plan.DataStartRow;
            int maxRow = plan.DataEndRow;
            long rowH = RowHeightEmu(3);
            long pageDataTop = RowTopEmu(3);
            long cellEdgeX = side == "left" ? ColLeftEmu(ImageFirstCol) : ColLeftEmu(ImageLastColExcl);

            // 单调无重叠行求解 + 簇级 2-opt/重插几何交叉消除：
            // 既保持每个气缸+H/W 簇成员紧密相邻，又在数学上消除因 X 深度差异引起的真实 2D 箭头线段交叉（含非相邻交叉）
            int[] assigned = SolveMonotonicRows(ComputeIdealRows(ordered, plan, minRow, maxRow, pageDataTop, rowH), minRow, maxRow);
            if (orderedClusters.Count >= 2 && orderedClusters.Count <= 80) {
                UncrossClusterOrder(orderedClusters, ordered, ref assigned, plan, cellEdgeX, minRow, maxRow, pageDataTop, rowH);
            }

            for (int i = 0; i < n; i++) {
                var pt = ordered[i];
                int excelRow = assigned[i];
                int rowOffset = excelRow - plan.StartRow;

                LineupRecord rec = ResolveRecord(pt, recordsById, recordsByNum);
                string num = rec != null && !string.IsNullOrWhiteSpace(rec.Number) ? rec.Number.Trim() : (pt.Number ?? "").Trim();
                string desc = rec != null ? (rec.Description ?? "") : (pt.Description ?? "");
                string addr = rec != null ? (rec.Address ?? "") : "";
                int bomRow = 0;
                if (bomRowByNum != null && num.Length > 0) bomRowByNum.TryGetValue(num, out bomRow);

                var c = new LineupCadCallout {
                    Point = pt,
                    Side = side,
                    ExcelRow = excelRow,
                    BomRow = bomRow,
                    Number = num,
                    Description = desc,
                    Address = addr,
                    Tag = pt.Tag ?? "",
                    HasArrow = pt.State == "ok"
                };

                if (c.HasArrow) {
                    long sx = plan.ImageLeftEmu + (long)Math.Round(Clamp01(pt.X) * plan.ImageWidthEmu);
                    long sy = plan.ImageTopEmu + (long)Math.Round(Clamp01(pt.Y) * plan.ImageHeightEmu);
                    long ex = cellEdgeX;
                    long ey = RowTopEmu(rowOffset) + RowHeightEmu(rowOffset) / 2;
                    c.StartX = sx; c.StartY = sy; c.EndX = ex; c.EndY = ey;

                    long minX = Math.Min(sx, ex), maxX = Math.Max(sx, ex);
                    long minY = Math.Min(sy, ey), maxY = Math.Max(sy, ey);
                    // 防止完全水平/垂直退化导致 ext=0 某些查看器不渲染箭头
                    if (maxX == minX) maxX = minX + EmuPerPx;
                    if (maxY == minY) maxY = minY + EmuPerPx;

                    c.FromAnchor = ToAnchor(minX, minY, plan.StartRow, plan.RowCount);
                    c.ToAnchor = ToAnchor(maxX, maxY, plan.StartRow, plan.RowCount);
                    c.FlipH = ex < sx;
                    c.FlipV = ey < sy;
                }
                plan.Callouts.Add(c);
            }
        }

        static int[] ComputeIdealRows(List<LineupLocationPoint> ordered, LineupCadPagePlan plan, int minRow, int maxRow, long pageDataTop, long rowH) {
            int n = ordered.Count;
            int[] ideal = new int[n];
            for (int i = 0; i < n; i++) {
                var p = ordered[i];
                if (p.State == "ok") {
                    long targetY = plan.ImageTopEmu + (long)Math.Round(Clamp01(p.Y) * plan.ImageHeightEmu);
                    int offset = (int)Math.Round((targetY - pageDataTop - rowH / 2.0) / (double)rowH);
                    ideal[i] = Math.Max(minRow, Math.Min(maxRow, minRow + offset));
                } else {
                    ideal[i] = maxRow;
                }
            }
            return ideal;
        }

        static bool SegmentsProperlyIntersect(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy) {
            double d1 = (dx - cx) * (ay - cy) - (dy - cy) * (ax - cx);
            double d2 = (dx - cx) * (by - cy) - (dy - cy) * (bx - cx);
            double d3 = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            double d4 = (bx - ax) * (dy - ay) - (by - ay) * (dx - ax);
            return ((d1 > 1e-3 && d2 < -1e-3) || (d1 < -1e-3 && d2 > 1e-3))
                && ((d3 > 1e-3 && d4 < -1e-3) || (d3 < -1e-3 && d4 > 1e-3));
        }

        static int CountOrderCrossings(List<LineupLocationPoint> ordered, int[] assigned, LineupCadPagePlan plan, long cellEdgeX) {
            int n = ordered.Count;
            var sx = new double[n];
            var sy = new double[n];
            var ey = new double[n];
            var ok = new bool[n];
            for (int i = 0; i < n; i++) {
                var pt = ordered[i];
                if (pt.State != "ok") continue;
                ok[i] = true;
                sx[i] = plan.ImageLeftEmu + Clamp01(pt.X) * plan.ImageWidthEmu;
                sy[i] = plan.ImageTopEmu + Clamp01(pt.Y) * plan.ImageHeightEmu;
                int rowOff = assigned[i] - plan.StartRow;
                ey[i] = RowTopEmu(rowOff) + RowHeightEmu(rowOff) * 0.5;
            }
            int crossings = 0;
            for (int i = 0; i < n; i++) {
                if (!ok[i]) continue;
                for (int j = i + 1; j < n; j++) {
                    if (!ok[j]) continue;
                    if (SegmentsProperlyIntersect(sx[i], sy[i], cellEdgeX, ey[i], sx[j], sy[j], cellEdgeX, ey[j])) {
                        crossings++;
                    }
                }
            }
            return crossings;
        }

        static List<LineupLocationPoint> FlattenClusters(List<PointCluster> orderedClusters) {
            var res = new List<LineupLocationPoint>();
            foreach (var cl in orderedClusters) {
                foreach (var m in cl.Members.OrderBy(p => p.State == "ok" ? p.Y : 2.0).ThenBy(p => p.Number ?? "", StringComparer.OrdinalIgnoreCase)) {
                    res.Add(m);
                }
            }
            return res;
        }

        static int ComputeIdealDisplacement(int[] assigned, int[] ideal) {
            int sum = 0;
            for (int i = 0; i < assigned.Length; i++) sum += Math.Abs(assigned[i] - ideal[i]);
            return sum;
        }

        static List<KeyValuePair<int, int>> FindCrossingClusterPairs(
            List<PointCluster> orderedClusters,
            List<LineupLocationPoint> ordered,
            int[] assigned,
            LineupCadPagePlan plan,
            long cellEdgeX,
            int okClusterCount) {
            int n = ordered.Count;
            var ownerCluster = new int[n];
            int pIdx = 0;
            for (int ci = 0; ci < orderedClusters.Count; ci++) {
                int cnt = orderedClusters[ci].Members.Count;
                for (int k = 0; k < cnt && pIdx < n; k++) ownerCluster[pIdx++] = ci;
            }
            var sx = new double[n];
            var sy = new double[n];
            var ey = new double[n];
            var ok = new bool[n];
            for (int i = 0; i < n; i++) {
                var pt = ordered[i];
                if (pt.State != "ok" || ownerCluster[i] >= okClusterCount) continue;
                ok[i] = true;
                sx[i] = plan.ImageLeftEmu + Clamp01(pt.X) * plan.ImageWidthEmu;
                sy[i] = plan.ImageTopEmu + Clamp01(pt.Y) * plan.ImageHeightEmu;
                int rowOff = assigned[i] - plan.StartRow;
                ey[i] = RowTopEmu(rowOff) + RowHeightEmu(rowOff) * 0.5;
            }
            var seen = new HashSet<long>();
            var pairs = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < n; i++) {
                if (!ok[i]) continue;
                for (int j = i + 1; j < n; j++) {
                    if (!ok[j]) continue;
                    int c1 = ownerCluster[i], c2 = ownerCluster[j];
                    if (c1 == c2) continue;
                    if (SegmentsProperlyIntersect(sx[i], sy[i], cellEdgeX, ey[i], sx[j], sy[j], cellEdgeX, ey[j])) {
                        int lo = Math.Min(c1, c2), hi = Math.Max(c1, c2);
                        long key = ((long)lo << 32) | (uint)hi;
                        if (seen.Add(key)) pairs.Add(new KeyValuePair<int, int>(lo, hi));
                    }
                }
            }
            return pairs;
        }

        static void UncrossClusterOrder(
            List<PointCluster> orderedClusters,
            List<LineupLocationPoint> ordered,
            ref int[] assigned,
            LineupCadPagePlan plan,
            long cellEdgeX,
            int minRow,
            int maxRow,
            long pageDataTop,
            long rowH) {
            int curCross = CountOrderCrossings(ordered, assigned, plan, cellEdgeX);
            if (curCross == 0) return;

            int okClusterCount = orderedClusters.Count(c => c.IsOk);
            int[] curIdeal = ComputeIdealRows(ordered, plan, minRow, maxRow, pageDataTop, rowH);
            int curDisp = ComputeIdealDisplacement(assigned, curIdeal);

            for (int iter = 0; iter < 40 && curCross > 0; iter++) {
                bool improved = false;
                var crossPairs = FindCrossingClusterPairs(orderedClusters, ordered, assigned, plan, cellEdgeX, okClusterCount);
                if (crossPairs.Count == 0) break;

                // 优先针对实际发生交叉的簇对 (lo, hi) 尝试：直接交换、把 lo 插到 hi 后、把 hi 插到 lo 前（彻底跳出仅相邻交换的局部极小）
                int bestCross = curCross;
                int bestDisp = curDisp;
                List<PointCluster> bestClusters = null;
                List<LineupLocationPoint> bestOrdered = null;
                int[] bestAssigned = null;

                Action<List<PointCluster>> evalCandidate = candClusters => {
                    var candOrdered = FlattenClusters(candClusters);
                    var candIdeal = ComputeIdealRows(candOrdered, plan, minRow, maxRow, pageDataTop, rowH);
                    var candAssigned = SolveMonotonicRows(candIdeal, minRow, maxRow);
                    int candCross = CountOrderCrossings(candOrdered, candAssigned, plan, cellEdgeX);
                    if (candCross < bestCross) {
                        bestCross = candCross;
                        bestDisp = ComputeIdealDisplacement(candAssigned, candIdeal);
                        bestClusters = candClusters;
                        bestOrdered = candOrdered;
                        bestAssigned = candAssigned;
                    } else if (candCross == bestCross && candCross < curCross) {
                        int d = ComputeIdealDisplacement(candAssigned, candIdeal);
                        if (d < bestDisp) {
                            bestDisp = d;
                            bestClusters = candClusters;
                            bestOrdered = candOrdered;
                            bestAssigned = candAssigned;
                        }
                    }
                };

                foreach (var pair in crossPairs) {
                    int lo = pair.Key, hi = pair.Value;
                    // 1. 直接交换 (lo, hi)
                    var cSwap = new List<PointCluster>(orderedClusters);
                    var tmp = cSwap[lo]; cSwap[lo] = cSwap[hi]; cSwap[hi] = tmp;
                    evalCandidate(cSwap);
                    if (bestCross == 0) break;

                    if (hi - lo > 1) {
                        // 2. 把 lo 移到 hi 后面
                        var cMoveLo = new List<PointCluster>(orderedClusters);
                        var itemLo = cMoveLo[lo];
                        cMoveLo.RemoveAt(lo);
                        cMoveLo.Insert(hi, itemLo);
                        evalCandidate(cMoveLo);
                        if (bestCross == 0) break;

                        // 3. 把 hi 移到 lo 前面
                        var cMoveHi = new List<PointCluster>(orderedClusters);
                        var itemHi = cMoveHi[hi];
                        cMoveHi.RemoveAt(hi);
                        cMoveHi.Insert(lo, itemHi);
                        evalCandidate(cMoveHi);
                        if (bestCross == 0) break;
                    }
                }

                if (bestClusters != null && bestCross < curCross) {
                    orderedClusters.Clear();
                    orderedClusters.AddRange(bestClusters);
                    ordered.Clear();
                    ordered.AddRange(bestOrdered);
                    assigned = bestAssigned;
                    curCross = bestCross;
                    curDisp = bestDisp;
                    improved = true;
                }
                if (!improved) break;
            }
        }

        internal static int CountSideCrossings(IList<LineupCadCallout> callouts, string side) {
            if (callouts == null) return 0;
            var list = callouts.Where(c => c != null && c.HasArrow && c.Side == side).ToList();
            int cnt = 0;
            for (int i = 0; i < list.Count; i++) {
                for (int j = i + 1; j < list.Count; j++) {
                    if (SegmentsProperlyIntersect(
                        list[i].StartX, list[i].StartY, list[i].EndX, list[i].EndY,
                        list[j].StartX, list[j].StartY, list[j].EndX, list[j].EndY)) {
                        cnt++;
                    }
                }
            }
            return cnt;
        }

        // Pool-Adjacent-Violators (PAV) 最小二乘单调行求解：在满足 r[i] >= r[i-1] + 1 的约束下，最小化 Σ(r[i] - ideal[i])²
        public static int[] SolveMonotonicRows(int[] ideal, int minRow, int maxRow) {
            int n = ideal.Length;
            if (n == 0) return new int[0];
            // 变换 z[i] = ideal[i] - i，问题转为单调不减 z'[0] <= z'[1] <= ... <= z'[n-1]
            var blocks = new List<double[]>(); // [startIdx, count, sumZ]
            for (int i = 0; i < n; i++) {
                double z = ideal[i] - i;
                blocks.Add(new[] { (double)i, 1.0, z });
                while (blocks.Count >= 2) {
                    var last = blocks[blocks.Count - 1];
                    var prev = blocks[blocks.Count - 2];
                    if (prev[2] / prev[1] > last[2] / last[1]) {
                        prev[1] += last[1];
                        prev[2] += last[2];
                        blocks.RemoveAt(blocks.Count - 1);
                    } else break;
                }
            }
            var res = new int[n];
            foreach (var b in blocks) {
                int s = (int)b[0];
                int cnt = (int)b[1];
                int avg = (int)Math.Round(b[2] / b[1]);
                for (int k = 0; k < cnt; k++) res[s + k] = avg + s + k;
            }
            // 边界夹紧并保持严格递增：顶部越界仅局部向下顺推碰撞行，避免把下方空隙充足的无关行整体推歪
            if (res[0] < minRow) {
                res[0] = minRow;
                for (int i = 1; i < n; i++) if (res[i] <= res[i - 1]) res[i] = res[i - 1] + 1;
            }
            if (res[n - 1] > maxRow) {
                res[n - 1] = maxRow;
                for (int i = n - 2; i >= 0; i--) if (res[i] >= res[i + 1]) res[i] = res[i + 1] - 1;
            }
            for (int i = 0; i < n; i++) {
                int lo = minRow + i;
                int hi = maxRow - (n - 1 - i);
                if (res[i] < lo) res[i] = lo;
                if (res[i] > hi) res[i] = hi;
            }
            return res;
        }

        static LineupRecord ResolveRecord(LineupLocationPoint pt, IDictionary<string, LineupRecord> byId, IDictionary<string, LineupRecord> byNum) {
            LineupRecord rec = null;
            if (byId != null && !string.IsNullOrEmpty(pt.Id) && byId.TryGetValue(pt.Id, out rec)) return rec;
            if (byNum != null && !string.IsNullOrWhiteSpace(pt.Number) && byNum.TryGetValue(pt.Number.Trim(), out rec)) return rec;
            return null;
        }

        static double Clamp01(double v) {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0.5;
            return v < 0 ? 0 : (v > 1 ? 1 : v);
        }
    }
}
