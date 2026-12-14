using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using D=SolidEdgeDraft;
using S=SolidEdgeFrameworkSupport;

namespace TianGongCadSuite {
    // Wave 3 单零件智能公差引擎（部分类）：
    // 纯基于单零件自身几何与特征规则，无装配体依赖，全部受 DrawingOptions 5 项公差子开关控制：
    //   1. 基准 A 自动挂载（主视图/侧视图/剖视图上的安装底面，或在车床轴上挂在主轴线上）；
    //   2. 轴承座孔（如衬套块 02-003 Ø28）→ H7 + 垂直度 ⊥Ø0.03 A + 平行度 ∥0.03 A + Ra1.6；
    //   3. 直线导轨安装面（≥3 个标准导轨孔距螺纹孔排，如 02-031 的 5×M5@60）→ 基准 A + 平面度 0.02 + Ra3.2 + 靠山垂直度 0.02 A；
    //   4. 车床轴/定位销外径配合（k6 / g6）+ 同轴度 ◎Ø0.02 A + Ra1.6。
    public static partial class DrawingMaker {
        sealed class Wave3TolStats {
            public int PinGroups, PinHoles;
            public int BearingBores, BearingShafts, GuidePins;
            public bool HasGuideRail;
            public bool HasLargePlateFlatness;
            public bool HasDatumA;
            public bool HasRoughness;
        }

        // 在侧视 / 俯视 / 剖视图上给安装底面挂基准（自动避开剖面字母 A），并在需要时追加平行度 / 平面度 / 粗糙度 / 轴承孔垂直度 / 大底板平面度
        static void ApplySmartPlateAndBearingTolerances(DwgWriter w, Dictionary<DwgViewRole, D.DrawingView> views,
            Dictionary<DwgViewRole, List<DwgEdge>> edges, Dictionary<DwgViewRole, double[]> cboxes,
            List<ModelHole> holes, List<ModelHole> pins, double[] range, ModelFacts facts,
            DrawingOptions opt, Wave3TolStats stats, string primaryDatum){
            if (opt == null) return;
            if (string.IsNullOrEmpty(primaryDatum)) primaryDatum = "A";
            if (facts.ProcessCategory == DrawingProcessCategory.AluminumProfileSingle
                || facts.ProcessCategory == DrawingProcessCategory.AluminumProfileFrame
                || facts.ProcessCategory == DrawingProcessCategory.NonMetal
                || facts.MaterialFamily == DrawingMaterialFamily.NonMetal
                || facts.ProcessCategory == DrawingProcessCategory.SheetMetalThin
                || facts.ProcessCategory == DrawingProcessCategory.SheetMetalStandard
                || facts.ProcessCategory == DrawingProcessCategory.SheetMetalHeavy) return;

            var main = views[DwgViewRole.Main];
            var mainEdges = edges[DwgViewRole.Main];
            var mainBox = DrawingPlan.Box(mainEdges);
            var mainMap = HoleMap(main, mainEdges, holes, range);
            var mainThreads = DrawingViewRead.Threads(main);

            // 1. 识别主视图上的直线导轨安装孔排（如 5×M5 间距 60mm）
            GuideRailMatch rail = null;
            if (opt.TolGuideRails && facts.PartKind == DrawingPartKind.Standard) {
                var mainCircles = mainEdges.Where(ed => ed.Kind == DwgKind.Circle).ToList();
                rail = DrawingTolerance.DetectGuideRailPattern(mainCircles, c => {
                    ModelHole mh;
                    if (mainMap.TryGetValue(c, out mh) && mh != null && mh.Spec != null && mh.Spec.Kind == HoleKind.Tapped) return true;
                    return DrawingPlan.ThreadFromEdges(c, mainThreads).Length > 0;
                }, mainBox);
                if (rail != null) stats.HasGuideRail = true;
            }

            // 1.5 大底板 / 焊接骨架安装平面度参考值（0.1 / 0.15 / 0.2）
            double partMaxMm = Math.Max(facts.Size[0], Math.Max(facts.Size[1], facts.Size[2])) * 1000.0;
            string largeFlatTol = (!stats.HasGuideRail && opt.TolDatumsAndGdt)
                ? DrawingStandardsRules.LargeFaceFlatnessTolMm(facts.ProcessCategory, partMaxMm) : "";

            // 2. 挑一个最适合展示安装底面轮廓的副视图（优先 Below/剖视，其次 Right）
            DwgViewRole sideRole = DwgViewRole.Iso;
            if (views.ContainsKey(DwgViewRole.Below) && edges.ContainsKey(DwgViewRole.Below)) sideRole = DwgViewRole.Below;
            else if (views.ContainsKey(DwgViewRole.Right) && edges.ContainsKey(DwgViewRole.Right)) sideRole = DwgViewRole.Right;

            bool needDatum = opt.TolDatumsAndGdt && (stats.PinHoles > 0 || stats.BearingBores > 0 || stats.HasGuideRail || largeFlatTol.Length > 0);
            DwgEdge datumFaceEdge = null;
            DwgEdge oppFaceEdge = null;
            D.DrawingView sideView = sideRole != DwgViewRole.Iso ? views[sideRole] : null;
            double[] sideCbox = sideRole != DwgViewRole.Iso && cboxes.ContainsKey(sideRole) ? cboxes[sideRole] : null;

            if (sideView != null && sideCbox != null) {
                var se = edges[sideRole];
                var sbox = DrawingPlan.Box(se);
                bool horizFace = (sideRole == DwgViewRole.Below);
                const double tol = 2e-4;
                // 卧放立柱型焊接件（如 009 缓存按钮盒支架：长轴 1020mm 沿 X 卧放，两端 150×150×10 安装底板呈竖直边 x=lo/hi，而 y=lo/hi 仅是 10mm 板厚侧棱）：
                // 若竖直端面外沿长度显著大于水平外沿（>2.5 倍），则真正的安装底面/顶面为竖直端面。
                if (facts.ProcessCategory == DrawingProcessCategory.Weldment && horizFace) {
                    var bestH = se.Where(ed => ed.Kind == DwgKind.Line && ed.IsHorizontal && (Math.Abs(ed.Y1 - sbox[1]) <= tol || Math.Abs(ed.Y1 - sbox[3]) <= tol))
                        .OrderByDescending(ed => ed.Length).FirstOrDefault();
                    var bestV = se.Where(ed => ed.Kind == DwgKind.Line && ed.IsVertical && (Math.Abs(ed.X1 - sbox[0]) <= tol || Math.Abs(ed.X1 - sbox[2]) <= tol))
                        .OrderByDescending(ed => ed.Length).FirstOrDefault();
                    if (bestV != null && (bestH == null || bestV.Length > bestH.Length * 2.5)) {
                        horizFace = false;
                    }
                }
                double lo = horizFace ? sbox[1] : sbox[0];
                double hi = horizFace ? sbox[3] : sbox[2];
                // 主视图背面/安装面（Below 里通常是底边或顶边最长轮廓线）
                datumFaceEdge = se.Where(ed => ed.Kind == DwgKind.Line && (horizFace ? (ed.IsHorizontal && Math.Abs(ed.Y1 - lo) <= tol) : (ed.IsVertical && Math.Abs(ed.X1 - lo) <= tol)))
                    .OrderByDescending(ed => ed.Length).FirstOrDefault();
                oppFaceEdge = se.Where(ed => ed.Kind == DwgKind.Line && (horizFace ? (ed.IsHorizontal && Math.Abs(ed.Y1 - hi) <= tol) : (ed.IsVertical && Math.Abs(ed.X1 - hi) <= tol)))
                    .OrderByDescending(ed => ed.Length).FirstOrDefault();

                // 挂基准（存在剖视 A-A 时自动为 B，绝不撞字母；若下方/左侧已被坐标尺寸基线占据则自动外移或改挂到右侧净空端面，防止竖直边基准框朝实体内部水平倒扣）
                if (needDatum && datumFaceEdge != null) {
                    var useDatumEdge = datumFaceEdge;
                    double px = horizFace ? (datumFaceEdge.X1 + datumFaceEdge.X2) * 0.25 + Math.Min(datumFaceEdge.X1, datumFaceEdge.X2) * 0.5 : datumFaceEdge.X1;
                    double py = horizFace ? datumFaceEdge.Y1 : (datumFaceEdge.Y1 + datumFaceEdge.Y2) * 0.5;
                    var sp = DwgWriter.ToSheet(sideView, px, py);
                    var textPos = horizFace ? new[] { sp[0], sideCbox[1] - 0.0085 } : new[] { sideCbox[0] - 0.0085, sp[1] };
                    if (w.Space != null) {
                        var probeBox = new[] { textPos[0] - 0.0038, textPos[1] - 0.0038, textPos[0] + 0.0038, textPos[1] + 0.0038 };
                        if (!w.Space.Free(probeBox) || textPos[1] < 0.049 || textPos[0] < 0.010) {
                            if (horizFace) {
                                double rx = Math.Max(datumFaceEdge.X1, datumFaceEdge.X2);
                                var rsp = DwgWriter.ToSheet(sideView, rx, py);
                                px = rx;
                                textPos = new[] { Math.Max(sideCbox[2], rsp[0]) + 0.0085, rsp[1] };
                            } else {
                                var farLeft = new[] { sideCbox[0] - 0.0175, sp[1] };
                                var farProbe = new[] { farLeft[0] - 0.0038, farLeft[1] - 0.0038, farLeft[0] + 0.0038, farLeft[1] + 0.0038 };
                                if (farLeft[0] >= 0.010 && w.Space.Free(farProbe)) {
                                    textPos = farLeft;
                                } else if (oppFaceEdge != null && facts.ProcessCategory == DrawingProcessCategory.Weldment) {
                                    // 卧放焊接件两端均为安装平板：左侧紧贴坐标串时，将基准 A 挂到右侧安装端板下部外侧，与中上部 Ra3.2 / 平面度上下错开
                                    useDatumEdge = oppFaceEdge;
                                    px = oppFaceEdge.X1;
                                    py = Math.Min(oppFaceEdge.Y1, oppFaceEdge.Y2) + oppFaceEdge.Length * 0.14;
                                    var rsp = DwgWriter.ToSheet(sideView, px, py);
                                    textPos = new[] { Math.Max(sideCbox[2], rsp[0]) + 0.0090, rsp[1] };
                                } else {
                                    double ty = Math.Max(datumFaceEdge.Y1, datumFaceEdge.Y2);
                                    var tsp = DwgWriter.ToSheet(sideView, px, ty);
                                    py = ty;
                                    textPos = new[] { Math.Max(0.010, sideCbox[0] - 0.0090), Math.Max(sideCbox[3], tsp[1]) + 0.0075 };
                                }
                            }
                        }
                    }
                    if (w.Datum(sideView, useDatumEdge, px, py, textPos, primaryDatum)) stats.HasDatumA = true;
                }

                // 轴承座块（如 02-003）：对面加平行度 ∥0.03；若 Below 为剖视则给剖视轴承孔壁加 ⊥Ø0.03 + Ra1.6
                if (opt.TolBearings && stats.BearingBores > 0) {
                    if (opt.TolDatumsAndGdt && stats.HasDatumA && oppFaceEdge != null) {
                        double px = horizFace ? (oppFaceEdge.X1 + oppFaceEdge.X2) * 0.5 : oppFaceEdge.X1;
                        double py = horizFace ? oppFaceEdge.Y1 : (oppFaceEdge.Y1 + oppFaceEdge.Y2) * 0.5;
                        var sp = DwgWriter.ToSheet(sideView, px, py);
                        var tp = horizFace ? new[] { sideCbox[2] + 0.010, sp[1] + 0.006 } : new[] { sp[0] + 0.010, sideCbox[3] + 0.006 };
                        w.FcfOnEdge(sideView, oppFaceEdge, px, py, tp, DrawingTolerance.ParallelismFrameFor(primaryDatum));
                    }
                    // 在剖视 / 侧视图里查找轴承孔内壁竖线/横线挂 Ra1.6 与垂直度 ⊥Ø0.03
                    bool sideIsSec = false; try { sideIsSec = sideView.DrawingViewType == D.DrawingViewTypeConstants.igXSectionView; } catch { }
                    if (sideIsSec) {
                        // 寻找落在内部对称位置的较长轴承孔壁线（垂直于基准面）：粗糙度挂左侧孔壁、垂直度框挂右侧孔壁并置于右侧中部空白带，避开底部基准 B 与顶部平行度框
                        var boreWalls = se.Where(ed => ed.Kind == DwgKind.Line && ed.IsVertical && ed.X1 > sbox[0] + 0.002 && ed.X1 < sbox[2] - 0.002 && ed.Length >= 0.004)
                            .OrderByDescending(ed => Math.Round(ed.Length * 1000.0)).ToList();
                        if (boreWalls.Count > 0) {
                            double topLen = Math.Round(boreWalls[0].Length * 1000.0);
                            var bestWalls = boreWalls.Where(ed => Math.Round(ed.Length * 1000.0) >= topLen - 1.0).ToList();
                            var leftWall = bestWalls.OrderBy(ed => ed.X1).First();
                            var rightWall = bestWalls.OrderByDescending(ed => ed.X1).First();
                            double wyL = Math.Min(leftWall.Y1, leftWall.Y2) + leftWall.Length * 0.62;
                            if (opt.TolRoughness && w.Roughness(sideView, leftWall, new[] { leftWall.X1, wyL }, DrawingTolerance.BearingRoughness)) {
                                stats.HasRoughness = true;
                            }
                            if (opt.TolDatumsAndGdt && stats.HasDatumA) {
                                double wyR = (rightWall.Y1 + rightWall.Y2) * 0.5;
                                double wySheet = DwgWriter.ToSheet(sideView, rightWall.X1, wyR)[1];
                                double safeMidY = Math.Max(sideCbox[1] + 0.0115, Math.Min(sideCbox[3] - 0.0045, wySheet + 0.0020));
                                var tp = new[] { sideCbox[2] + 0.010, safeMidY };
                                w.FcfOnEdge(sideView, rightWall, rightWall.X1, wyR, tp, DrawingTolerance.PerpendicularityDiaFrameFor(primaryDatum));
                            }
                        }
                    }
                }

                // 导轨安装面：在安装面上加平面度 ⏥0.02 + Ra3.2；若存在 1.5~12mm 低靠山台阶，对靠山侧面加 ⊥0.02
                if (opt.TolGuideRails && stats.HasGuideRail && oppFaceEdge != null) {
                    double oxLo = Math.Min(oppFaceEdge.X1, oppFaceEdge.X2), oxHi = Math.Max(oppFaceEdge.X1, oppFaceEdge.X2);
                    double px = horizFace ? (oxLo + (oxHi - oxLo) * 0.65) : oppFaceEdge.X1;
                    double py = horizFace ? oppFaceEdge.Y1 : (oppFaceEdge.Y1 + oppFaceEdge.Y2) * 0.5;
                    if (opt.TolRoughness && w.Roughness(sideView, oppFaceEdge, new[] { px, py }, DrawingTolerance.MatingRoughness, sideCbox)) {
                        stats.HasRoughness = true;
                    }
                    if (opt.TolDatumsAndGdt) {
                        var sp = DwgWriter.ToSheet(sideView, px, py);
                        var tp = horizFace ? new[] { sp[0] + 0.012, sideCbox[3] + 0.009 } : new[] { sideCbox[2] + 0.010, sp[1] + 0.005 };
                        w.FcfOnEdge(sideView, oppFaceEdge, px, py, tp, DrawingTolerance.FlatnessFrame);
                        // 寻找邻近 1.5~12mm 的低靠山台阶竖边
                        if (horizFace && stats.HasDatumA) {
                            var shoulder = se.Where(ed => ed.Kind == DwgKind.Line && ed.IsVertical
                                && ed.X1 > sbox[0] + 0.002 && ed.X1 < sbox[2] - 0.002
                                && ed.Length >= 0.0015 && ed.Length <= 0.012
                                && (Math.Abs(Math.Max(ed.Y1, ed.Y2) - hi) <= tol || Math.Abs(Math.Min(ed.Y1, ed.Y2) - lo) <= tol))
                                .OrderByDescending(ed => ed.Length).FirstOrDefault();
                            if (shoulder != null) {
                                double sy = (shoulder.Y1 + shoulder.Y2) * 0.5;
                                var ssp = DwgWriter.ToSheet(sideView, shoulder.X1, sy);
                                w.FcfOnEdge(sideView, shoulder, shoulder.X1, sy, new[] { ssp[0] + 0.012, sideCbox[3] + 0.014 }, DrawingTolerance.PerpendicularityFrameFor(primaryDatum));
                            }
                        }
                    }
                } else if (largeFlatTol.Length > 0 && oppFaceEdge != null) {
                    // 大底板 / 焊接骨架安装平面：按跨度补平面度（0.1 / 0.15 / 0.2）与 Ra3.2（竖直端板上错开高度防止与底部 Datum A 及中部 Ra3.2 叠碰）
                    double oxLo = Math.Min(oppFaceEdge.X1, oppFaceEdge.X2), oxHi = Math.Max(oppFaceEdge.X1, oppFaceEdge.X2);
                    double oyLo = Math.Min(oppFaceEdge.Y1, oppFaceEdge.Y2), oyHi = Math.Max(oppFaceEdge.Y1, oppFaceEdge.Y2);
                    double fcfPx = horizFace ? (oxLo + (oxHi - oxLo) * 0.65) : oppFaceEdge.X1;
                    double fcfPy = horizFace ? oppFaceEdge.Y1 : (oyLo + (oyHi - oyLo) * 0.86);
                    double raPx = horizFace ? (oxLo + (oxHi - oxLo) * 0.45) : oppFaceEdge.X1;
                    double raPy = horizFace ? oppFaceEdge.Y1 : (oyLo + (oyHi - oyLo) * 0.56);
                    var sp = DwgWriter.ToSheet(sideView, fcfPx, fcfPy);
                    var tp = horizFace ? new[] { sp[0] + 0.010, sideCbox[3] + 0.008 } : new[] { sideCbox[2] + 0.010, sp[1] + 0.004 };
                    if (w.FcfOnEdge(sideView, oppFaceEdge, fcfPx, fcfPy, tp, DrawingTolerance.FlatnessFrameFor(largeFlatTol))) {
                        stats.HasLargePlateFlatness = true;
                    }
                    if (opt.TolRoughness && w.Roughness(sideView, oppFaceEdge, new[] { raPx, raPy }, DrawingTolerance.MatingRoughness, sideCbox)) {
                        stats.HasRoughness = true;
                    }
                }
            }

            // 3. 定位销孔开口面粗糙度 Ra3.2（当启用粗糙度且存在销孔时）
            if (opt.TolRoughness && pins.Count > 0) {
                if (MatingFaces(w, views, edges, pins, range, cboxes) > 0) stats.HasRoughness = true;
            }
        }
    }
}
