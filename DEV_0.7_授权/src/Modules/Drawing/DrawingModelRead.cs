using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using A=SolidEdgeAssembly;
using P=SolidEdgePart;
using G=SolidEdgeGeometry;

namespace TianGongCadSuite {
    // 一键出图：读零件实体，统计选视图要用的特征（见 ModelFacts）。
    // 孔 = 凹的圆柱面（IsParamReversed，判据与配孔检查同一条，真机实测过）；同轴的几段（沉孔、螺纹底孔）只算一个孔。
    // 只认轴线沿 X/Y/Z 的孔和法向沿 X/Y/Z 的平面 —— 斜面、斜孔不参与选主视图（主视图总是正视图）。
    public static class DrawingModelRead {
        const double AxisCos = 0.9998;

        public static ModelFacts Facts(object document, double[] range){
            var f = new ModelFacts();
            for (int i = 0; i < 3; i++) f.Size[i] = Math.Abs(range[i + 3] - range[i]);
            f.SheetMetal = document is P.SheetMetalDocument;
            var offsets = new List<double>[] { new List<double>(), new List<double>(), new List<double>() };
            var holeAxes = new List<double[]>[] { new List<double[]>(), new List<double[]>(), new List<double[]>() };
            var bodies = new List<G.Body>(Bodies(document));
            f.BodyCount = bodies.Count;

            // 同轴回转面聚合：key = "axis|u|v"，记录外圆最大径、回转总面积、内孔半径集合（判车床件 + 台阶内孔）
            var revGroups = new List<RevGroup>();
            double solidVol = 0;
            bool hasNonAxisPlaneOnEnd = false;

            foreach (var body in bodies) {
                try { double vol = Math.Abs(body.Volume); if (!double.IsNaN(vol) && !double.IsInfinity(vol)) solidVol += vol; } catch { }
                G.Faces faces;
                try { faces = (G.Faces)body.get_Faces(G.FeatureTopologyQueryTypeConstants.igQueryAll); } catch { continue; }
                foreach (G.Face face in faces) {
                    double area = 0; try { area = Math.Abs(face.Area); } catch { }
                    if (!double.IsNaN(area) && !double.IsInfinity(area)) f.TotalSurfaceArea += area;
                    object geom; try { geom = face.Geometry; } catch { continue; }
                    var plane = geom as G.Plane;
                    if (plane != null) {
                        Array p = new double[3], n = new double[3];
                        try { plane.GetPlaneData(ref p, ref n); } catch { continue; }
                        int a = AxisOf(n);
                        if (a < 0) { Chamfer(face, n, range, f); continue; }
                        f.FaceArea[a] += area;
                        double pos = Convert.ToDouble(p.GetValue(a));
                        offsets[a].Add(pos);
                        // 统计沿另外两个方向贯穿 ≥70% 实体总长的窄平行平面（铝型材 T 型槽槽壁/槽底/内腔壁指纹）
                        try {
                            Array lo = new double[3], hi = new double[3];
                            face.GetExactRange(ref lo, ref hi);
                            for (int ext = 0; ext < 3; ext++) {
                                if (ext == a || f.Size[ext] < 0.02) continue;
                                double span = Math.Abs(Convert.ToDouble(hi.GetValue(ext)) - Convert.ToDouble(lo.GetValue(ext)));
                                if (span >= f.Size[ext] * 0.70) {
                                    f.FullSpanParallelPlanes[ext]++;
                                    // 严格落在截面内部的平行长条平面计入 T 型槽/内腔面
                                    double loA = Math.Min(range[a], range[a + 3]), hiA = Math.Max(range[a], range[a + 3]);
                                    if (pos > loA + 2e-4 && pos < hiA - 2e-4) f.TotalTslotPlanes++;
                                }
                            }
                        } catch { }
                        continue;
                    }
                    var cyl = geom as G.Cylinder;
                    if (cyl != null) {
                        bool hole; try { hole = face.IsParamReversed; } catch { continue; }
                        Array bp = new double[3], ax = new double[3]; double r = 0;
                        try { cyl.GetCylinderData(ref bp, ref ax, out r); } catch { continue; }
                        int a = AxisOf(ax);
                        if (a >= 0) {
                            double u = Convert.ToDouble(bp.GetValue((a + 1) % 3)), v = Convert.ToDouble(bp.GetValue((a + 2) % 3));
                            AccumulateRev(revGroups, a, V3.From(bp), u, v, r, area, hole);
                            if (hole) {
                                bool seen = false;
                                foreach (var h in holeAxes[a]) if (Math.Abs(h[0] - u) < 1e-5 && Math.Abs(h[1] - v) < 1e-5) { seen = true; break; }
                                if (!seen) holeAxes[a].Add(new[] { u, v });
                                if (f.SheetMetal) CollectSheetBendRadius(face, r, a, f);
                            } else {
                                EdgeRound(face, cyl, f);
                            }
                        } else if (hole && f.SheetMetal) {
                            CollectSheetBendRadius(face, r, -1, f);
                        } else if (!hole) {
                            EdgeRound(face, cyl, f);
                        }
                        continue;
                    }
                    var cone = geom as G.Cone;
                    if (cone != null) {
                        bool hole; try { hole = face.IsParamReversed; } catch { continue; }
                        try {
                            Array bp = new double[3], ax = new double[3]; double rr, ang; bool exp;
                            cone.GetConeData(ref bp, ref ax, out rr, out ang, out exp);
                            int a = AxisOf(ax);
                            if (a >= 0) {
                                double u = Convert.ToDouble(bp.GetValue((a + 1) % 3)), v = Convert.ToDouble(bp.GetValue((a + 2) % 3));
                                double maxR = rr;
                                try {
                                    Array lo = new double[3], hi = new double[3]; face.GetExactRange(ref lo, ref hi);
                                    double du = Math.Abs(Convert.ToDouble(hi.GetValue((a + 1) % 3)) - Convert.ToDouble(lo.GetValue((a + 1) % 3))) * 0.5;
                                    double dv = Math.Abs(Convert.ToDouble(hi.GetValue((a + 2) % 3)) - Convert.ToDouble(lo.GetValue((a + 2) % 3))) * 0.5;
                                    maxR = Math.Max(maxR, Math.Max(du, dv));
                                } catch { }
                                AccumulateRev(revGroups, a, V3.From(bp), u, v, maxR, area, hole);
                            }
                        } catch { }
                        if (!hole) ConeChamfer(face, cone, f);
                    }
                }
            }
            for (int a = 0; a < 3; a++) {
                var distinct = DrawingPlan.Distinct(offsets[a], 1e-5);
                f.PlaneOffsets[a].AddRange(distinct);
                f.Holes[a] = holeAxes[a].Count;
                f.Steps[a] = distinct.Count;
            }
            double bboxVol = f.Size[0] * f.Size[1] * f.Size[2];
            if (bboxVol > 1e-9 && solidVol > 0) f.FillRatio = solidVol / bboxVol;

            // 选出面积最大的同轴回转组，填充车床回转件特征
            RevGroup bestRev = null;
            foreach (var rg in revGroups) {
                if (rg.MaxOuterR <= 0) continue;
                if (bestRev == null || rg.Area > bestRev.Area) bestRev = rg;
            }
            if (bestRev != null) {
                f.RevAxis = bestRev.Axis;
                f.RevCenter = bestRev.Point;
                f.RevMaxOuterDiameter = bestRev.MaxOuterR * 2.0;
                f.RevSurfaceArea = bestRev.Area;
                f.RevSteppedBore = bestRev.InnerRadii.Count >= 2;
                // 若端面存在平行于主轴的平面且不在主轴外径边缘外（如键槽壁/扳手扁位），或存在偏心端面孔，记为需补端面图
                int u = (bestRev.Axis + 1) % 3, v = (bestRev.Axis + 2) % 3;
                if (f.PlaneOffsets[u].Count > 0 || f.PlaneOffsets[v].Count > 0) hasNonAxisPlaneOnEnd = true;
                f.RevHasNonCircularEnd = hasNonAxisPlaneOnEnd;
            }

            // 读取模型文件名、材料、表面处理、热处理、名称及钣金厚度，自动分流最终出图形态与工艺类别
            string docName = "", matName = "", surfTreat = "", heatTreat = "", partDispName = "";
            try { docName = Convert.ToString(((dynamic)document).Name) ?? ""; } catch { }
            try { ReadModelProperties(document, out matName, out surfTreat, out heatTreat, out partDispName); } catch { }
            f.ModelName = docName;
            f.Material = matName;
            f.SurfaceTreatment = surfTreat;
            f.HeatTreatment = heatTreat;
            f.PartDisplayName = partDispName;
            if (f.SheetMetal) f.SheetThicknessMm = ReadSheetThicknessMm(document, f);
            int extAxis;
            var pk = DrawingProfileRules.ClassifyProfileOrFrame(f, docName, matName, out extAxis);
            if (pk != DrawingPartKind.Standard) {
                f.PartKind = pk;
                f.ProfileExtrusionAxis = extAxis;
            } else if (DrawingLatheRules.IsLathePart(f)) {
                f.PartKind = DrawingPartKind.Lathe;
            }
            string stem = System.IO.Path.GetFileNameWithoutExtension(docName);
            var meta = f.ToMeta(stem);
            f.MaterialFamily = DrawingStandardsRules.ClassifyMaterial(matName, partDispName + " " + stem);
            f.ProcessCategory = DrawingStandardsRules.ClassifyProcess(f, meta, false);
            return f;
        }

        sealed class RevGroup {
            public int Axis;
            public V3 Point;
            public double U, V;
            public double MaxOuterR;
            public double Area;
            public readonly List<double> InnerRadii = new List<double>();
        }

        static void AccumulateRev(List<RevGroup> groups, int axis, V3 pt, double u, double v, double r, double area, bool isHole){
            RevGroup hit = null;
            foreach (var g in groups) {
                if (g.Axis == axis && Math.Abs(g.U - u) < 5e-5 && Math.Abs(g.V - v) < 5e-5) { hit = g; break; }
            }
            if (hit == null) {
                hit = new RevGroup { Axis = axis, Point = pt, U = u, V = v };
                groups.Add(hit);
            }
            hit.Area += area;
            if (isHole) {
                bool seen = false;
                foreach (double ir in hit.InnerRadii) if (Math.Abs(ir - r) < 5e-5) { seen = true; break; }
                if (!seen) hit.InnerRadii.Add(r);
            } else if (r > hit.MaxOuterR) {
                hit.MaxOuterR = r;
            }
        }

        internal static void ReadModelPropertiesForAudit(object document, out string material, out string surfaceTreatment, out string heatTreatment, out string partName, out string category8){
            ReadModelProperties(document, out material, out surfaceTreatment, out heatTreatment, out partName, out category8);
        }

        static void ReadModelProperties(object document, out string material, out string surfaceTreatment, out string heatTreatment, out string partName){
            string cat8;
            ReadModelProperties(document, out material, out surfaceTreatment, out heatTreatment, out partName, out cat8);
        }

        static void ReadModelProperties(object document, out string material, out string surfaceTreatment, out string heatTreatment, out string partName, out string category8){
            material = ""; surfaceTreatment = ""; heatTreatment = ""; partName = ""; category8 = "";
            try {
                dynamic props = ((dynamic)document).Properties;
                if (props == null) return;
                for (int i = 1; i <= (int)props.Count; i++) {
                    dynamic set = props.Item(i);
                    string sn = ""; try { sn = Convert.ToString(set.Name) ?? ""; } catch { }
                    if (!sn.Equals("MechanicalModeling", StringComparison.OrdinalIgnoreCase)
                        && !sn.Equals("Custom", StringComparison.OrdinalIgnoreCase)
                        && !sn.Equals("SummaryInformation", StringComparison.OrdinalIgnoreCase)) continue;
                    for (int j = 1; j <= (int)set.Count; j++) {
                        dynamic p = set.Item(j);
                        string pn = ""; try { pn = (Convert.ToString(p.Name) ?? "").Trim(); } catch { }
                        string pv = ""; try { pv = (Convert.ToString(p.Value) ?? "").Trim(); } catch { }
                        if (pn.Length == 0 || pv.Length == 0) continue;
                        if (material.Length == 0 && (pn.Equals("Material", StringComparison.OrdinalIgnoreCase) || pn == "材料" || pn == "材质")) {
                            material = pv;
                        } else if (surfaceTreatment.Length == 0 && (pn == "表面处理" || pn == "材料处理" || pn.Equals("SurfaceTreatment", StringComparison.OrdinalIgnoreCase))) {
                            surfaceTreatment = pv;
                        } else if (heatTreatment.Length == 0 && (pn == "热处理" || pn.Equals("HeatTreatment", StringComparison.OrdinalIgnoreCase))) {
                            heatTreatment = pv;
                        } else if (partName.Length == 0 && (pn == "零件名称" || pn == "零件名" || pn == "名称" || pn == "图纸名称" || pn == "标题" || pn.Equals("Title", StringComparison.OrdinalIgnoreCase))) {
                            partName = pv;
                        } else if (category8.Length == 0 && (pn == "零件八大类" || pn == "八大类" || pn == "零件类别")) {
                            category8 = pv;
                        }
                    }
                }
            } catch { }
        }

        // 读取 .asm 装配文档的结构框架特征、自定义属性与递归子件构成，供 ClassifyAssemblyRole 精准区分 BOM 总装图 vs 型材框架图 vs 方管焊接架图
        public static AssemblyFrameFacts ReadAssemblyFrameFacts(object asmDoc, string asmPath){
            var af = new AssemblyFrameFacts();
            af.FileStem = string.IsNullOrEmpty(asmPath) ? "" : Path.GetFileNameWithoutExtension(asmPath);
            if (asmDoc == null) return af;
            string mat, surf, heat, pname, cat8;
            ReadModelProperties(asmDoc, out mat, out surf, out heat, out pname, out cat8);
            af.Material = mat;
            af.SurfaceTreatment = surf;
            af.HeatTreatment = heat;
            af.PartName = pname;
            af.Category8 = cat8;
            try { af.StructuralFrameCount += (int)((dynamic)asmDoc).StructuralFrames.Count; } catch { }

            var distinctChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var distinctSubAsms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var walkedAsms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var leafMatCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var leafSecCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(asmPath)) {
                try { walkedAsms.Add(Path.GetFullPath(asmPath)); } catch { walkedAsms.Add(asmPath); }
            }
            WalkAssemblyForFrameFacts(asmDoc as A.AssemblyDocument, af.FileStem, 0, af, distinctChildren, distinctSubAsms, walkedAsms, leafMatCache, leafSecCache);
            af.DistinctOtherProjectPartCount = distinctChildren.Count;
            af.DistinctOtherProjectSubAsmCount = distinctSubAsms.Count;
            return af;
        }

        // 递归提取 .asm 框架/焊件在世界坐标系下的真实三维包围盒与全部子件三维孔特征（按文件名缓存子件孔解析，零磁盘写入）：
        //   · 铝型材框架（hideNonProfile=true）自动跳过与视图一致的非型材附件实例；
        //   · 将每个子零件的孔位 Point、孔轴 Axis 及开口方向精确经实例 4×4 刚体矩阵变换至装配世界坐标，使 HoleMap / Mouths / 盲孔螺纹深度在 .asm 焊件上 100% 生效。
        public static void ReadAssemblyWorldGeometry(object asmDoc, bool hideNonProfile, out double[] worldRange, out List<ModelHole> worldHoles){
            worldRange = null;
            worldHoles = new List<ModelHole>();
            var asm = asmDoc as A.AssemblyDocument;
            if (asm == null) return;
            double[] bounds = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            var holeCache = new Dictionary<string, List<ModelHole>>(StringComparer.OrdinalIgnoreCase);
            var bodyRangeCache = new Dictionary<string, List<double[]>>(StringComparer.OrdinalIgnoreCase);
            WalkAssemblyWorldGeometry(asm, Transform.Identity, hideNonProfile, 0, bounds, worldHoles, holeCache, bodyRangeCache);
            if (bounds[0] <= bounds[3] && bounds[1] <= bounds[4] && bounds[2] <= bounds[5]) {
                worldRange = bounds;
            }
        }

        static Transform ComposeTransform(Transform parent, Transform local){
            if (parent == null) return local ?? Transform.Identity;
            if (local == null) return parent;
            var lx = new V3(local.M[0], local.M[1], local.M[2]);
            var ly = new V3(local.M[4], local.M[5], local.M[6]);
            var lz = new V3(local.M[8], local.M[9], local.M[10]);
            var lo = new V3(local.M[12], local.M[13], local.M[14]);
            return Transform.Frame(parent.Point(lo), parent.Vector(lx), parent.Vector(ly), parent.Vector(lz));
        }

        static void WalkAssemblyWorldGeometry(A.AssemblyDocument asm, Transform parentTf, bool hideNonProfile, int depth,
            double[] bounds, List<ModelHole> worldHoles,
            Dictionary<string, List<ModelHole>> holeCache,
            Dictionary<string, List<double[]>> bodyRangeCache){
            if (asm == null || depth > 5) return;
            A.Occurrences occs = null;
            try { occs = asm.Occurrences; } catch { return; }
            if (occs == null) return;
            int n = 0; try { n = occs.Count; } catch { return; }
            for (int i = 1; i <= n; i++) {
                A.Occurrence occ = null;
                try { occ = occs.Item(i); } catch { continue; }
                if (occ == null) continue;
                try { if (!occ.Visible || occ.DisplayAsReference) continue; } catch { }
                string f = ""; try { f = occ.OccurrenceFileName ?? ""; } catch { }
                string cn = ""; try { cn = occ.Name ?? ""; } catch { }

                Transform occTf = parentTf;
                try {
                    Array mat = new double[16];
                    occ.GetMatrix(ref mat);
                    occTf = ComposeTransform(parentTf, new Transform(mat));
                } catch { continue; }

                bool isSub = false;
                try { isSub = occ.Subassembly; } catch { isSub = f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase); }
                if (isSub) {
                    A.AssemblyDocument subDoc = null;
                    try { subDoc = occ.OccurrenceDocument as A.AssemblyDocument; } catch { }
                    if (subDoc != null) {
                        WalkAssemblyWorldGeometry(subDoc, occTf, hideNonProfile, depth + 1, bounds, worldHoles, holeCache, bodyRangeCache);
                    }
                    continue;
                }

                if (hideNonProfile && DrawingStandardsRules.ShouldHideInProfileFrameView(f, cn)) continue;

                object leafDoc = null;
                try { leafDoc = occ.OccurrenceDocument; } catch { }
                if (leafDoc == null) continue;
                string cacheKey = f;
                try { if (f.Length > 0) cacheKey = Path.GetFullPath(f); } catch { }
                if (cacheKey.Length == 0) cacheKey = cn + "#" + i;

                List<double[]> localBoxes;
                if (!bodyRangeCache.TryGetValue(cacheKey, out localBoxes)) {
                    localBoxes = new List<double[]>();
                    foreach (var body in Bodies(leafDoc)) {
                        try {
                            Array bmin = new double[3], bmax = new double[3];
                            body.GetRange(ref bmin, ref bmax);
                            localBoxes.Add(new[] {
                                Convert.ToDouble(bmin.GetValue(0)), Convert.ToDouble(bmin.GetValue(1)), Convert.ToDouble(bmin.GetValue(2)),
                                Convert.ToDouble(bmax.GetValue(0)), Convert.ToDouble(bmax.GetValue(1)), Convert.ToDouble(bmax.GetValue(2))
                            });
                        } catch { }
                    }
                    bodyRangeCache[cacheKey] = localBoxes;
                }
                foreach (var lb in localBoxes) {
                    for (int c = 0; c < 8; c++) {
                        var pt = occTf.Point(new V3(lb[(c & 1) == 0 ? 0 : 3], lb[(c & 2) == 0 ? 1 : 4], lb[(c & 4) == 0 ? 2 : 5]));
                        if (pt.X < bounds[0]) bounds[0] = pt.X;
                        if (pt.Y < bounds[1]) bounds[1] = pt.Y;
                        if (pt.Z < bounds[2]) bounds[2] = pt.Z;
                        if (pt.X > bounds[3]) bounds[3] = pt.X;
                        if (pt.Y > bounds[4]) bounds[4] = pt.Y;
                        if (pt.Z > bounds[5]) bounds[5] = pt.Z;
                    }
                }

                // 型材标准挤压件不提取拉伸通长的端面中心挤压内腔孔，仅提取非挤压轴向的侧壁后加工孔或攻丝孔；焊件板材提取全部孔特征
                List<ModelHole> localHoles;
                if (!holeCache.TryGetValue(cacheKey, out localHoles)) {
                    localHoles = Holes(leafDoc);
                    holeCache[cacheKey] = localHoles;
                }
                bool isAluMember = hideNonProfile && DrawingStandardsRules.IsAluminumProfileMemberName(f, cn);
                double maxLocalSpan = 0;
                int extLocalAxis = -1;
                if (isAluMember && localBoxes.Count > 0) {
                    double sxL = localBoxes.Max(b => b[3]) - localBoxes.Min(b => b[0]);
                    double syL = localBoxes.Max(b => b[4]) - localBoxes.Min(b => b[1]);
                    double szL = localBoxes.Max(b => b[5]) - localBoxes.Min(b => b[2]);
                    maxLocalSpan = Math.Max(sxL, Math.Max(syL, szL));
                    extLocalAxis = szL >= sxL && szL >= syL ? 2 : (sxL >= syL ? 0 : 1);
                }
                foreach (var lh in localHoles) {
                    if (lh == null) continue;
                    if (isAluMember && extLocalAxis >= 0 && maxLocalSpan > 0.08) {
                        double[] la = { Math.Abs(lh.Axis.X), Math.Abs(lh.Axis.Y), Math.Abs(lh.Axis.Z) };
                        if (la[extLocalAxis] > 0.99 && (lh.Spec == null || lh.Spec.Kind != HoleKind.Tapped)) continue;
                    }
                    V3 wAxisRaw = occTf.Vector(lh.Axis);
                    if (!wAxisRaw.Finite || wAxisRaw.Length < 1e-9) continue;
                    var wh = new ModelHole {
                        Point = occTf.Point(lh.Point),
                        Axis = wAxisRaw.Unit(),
                        Radius = lh.Radius,
                        Lo = lh.Lo,
                        Hi = lh.Hi,
                        Depth = lh.Depth,
                        Through = lh.Through,
                        BlindLo = lh.BlindLo,
                        BlindHi = lh.BlindHi,
                        CbRadius = lh.CbRadius,
                        CbDepth = lh.CbDepth,
                        CsRadius = lh.CsRadius,
                        CsAngle = lh.CsAngle,
                        Spec = lh.Spec
                    };
                    foreach (var sg in lh.Segments) {
                        wh.Segments.Add(new ModelHole { Point = wh.Point, Axis = wh.Axis, Radius = sg.Radius, Lo = sg.Lo, Hi = sg.Hi, BlindLo = sg.BlindLo, BlindHi = sg.BlindHi });
                    }
                    worldHoles.Add(wh);
                }
            }
        }

        static void WalkAssemblyForFrameFacts(A.AssemblyDocument asm, string rootStem, int depth, AssemblyFrameFacts af,
            HashSet<string> distinctChildren, HashSet<string> distinctSubAsms, HashSet<string> walkedAsms,
            Dictionary<string, string> leafMatCache, Dictionary<string, string> leafSecCache){
            if (asm == null || depth > 4) return;
            A.Occurrences occs = null;
            try { occs = asm.Occurrences; } catch { return; }
            if (occs == null) return;
            int n = 0; try { n = occs.Count; } catch { }
            for (int i = 1; i <= n; i++) {
                A.Occurrence occ = null;
                try { occ = occs.Item(i); } catch { continue; }
                if (occ == null) continue;
                try { if (!occ.Visible || occ.DisplayAsReference) continue; } catch { }
                string f = ""; try { f = occ.OccurrenceFileName ?? ""; } catch { }
                string cn = ""; try { cn = occ.Name ?? ""; } catch { }
                string stem = "";
                if (f.Length > 0) {
                    try { stem = Path.GetFileNameWithoutExtension(f); } catch { stem = f; }
                }
                bool isSub = false;
                try { isSub = occ.Subassembly; } catch { isSub = f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase); }
                if (isSub) {
                    bool otherProj = DrawingStandardsRules.IsDistinctProjectManufacturedChild(stem, rootStem);
                    if (otherProj) {
                        distinctChildren.Add(stem);
                        distinctSubAsms.Add(stem);
                        continue;
                    }
                    string fullKey = f;
                    try { if (f.Length > 0) fullKey = Path.GetFullPath(f); } catch { }
                    if (fullKey.Length == 0 || walkedAsms.Add(fullKey)) {
                        A.AssemblyDocument subDoc = null;
                        try { subDoc = occ.OccurrenceDocument as A.AssemblyDocument; } catch { }
                        if (subDoc != null) {
                            try { af.StructuralFrameCount += (int)((dynamic)subDoc).StructuralFrames.Count; } catch { }
                            WalkAssemblyForFrameFacts(subDoc, rootStem, depth + 1, af, distinctChildren, distinctSubAsms, walkedAsms, leafMatCache, leafSecCache);
                        }
                    }
                    continue;
                }

                af.TotalLeafCount++;
                bool threePart;
                if (DrawingStandardsRules.IsAluminumProfileMemberName(f, cn)) {
                    af.AluProfileLeafCount++;
                    string tok = DrawingStandardsRules.ExtractSectionSpecToken(f, cn, out threePart);
                    tok = ResolveVerifiedMemberSectionToken(occ, f, cn, tok, false, leafSecCache);
                    if (tok.Length > 0) af.AluSectionTokens.Add(tok);
                } else if (DrawingStandardsRules.IsSteelSectionMemberName(f, cn)) {
                    af.SteelTubeLeafCount++;
                    string tok = DrawingStandardsRules.ExtractSectionSpecToken(f, cn, out threePart);
                    tok = ResolveVerifiedMemberSectionToken(occ, f, cn, tok, true, leafSecCache);
                    if (tok.Length > 0) af.SteelSectionTokens.Add(tok);
                } else if (DrawingBatch.IsStandardOrVendorName(f, cn)) {
                    af.StandardOrVendorLeafCount++;
                } else {
                    if (DrawingStandardsRules.IsWeldPlateOrBlockName(f, cn)) {
                        af.WeldPlateOrBlockLeafCount++;
                    }
                    bool isParentSub = DrawingStandardsRules.IsInternalSubPieceOfParent(stem, rootStem);
                    if (isParentSub) {
                        af.ParentSubPieceLeafCount++;
                    }
                    if (isParentSub || DrawingBatch.IsRawMemberOrGussetFile(f, DrawingBatch.IsPotentialFabricationAsmStem(rootStem))) {
                        af.InternalSubPieceLeafCount++;
                    }
                    if (DrawingStandardsRules.IsDistinctProjectManufacturedChild(stem, rootStem)) {
                        distinctChildren.Add(stem);
                    }
                }

                bool isCustomNonHardwareChild = !DrawingBatch.IsStandardOrVendorName(f, cn)
                    && (DrawingStandardsRules.IsSteelSectionMemberName(f, cn)
                        || DrawingStandardsRules.IsWeldPlateOrBlockName(f, cn)
                        || DrawingStandardsRules.IsDistinctProjectManufacturedChild(stem, rootStem)
                        || DrawingStandardsRules.IsInternalSubPieceOfParent(stem, rootStem)
                        || stem.Length > 0);
                if (string.IsNullOrEmpty(af.Material) && af.ChildMaterials.Count < 16 && isCustomNonHardwareChild) {
                    string mKey = f.Length > 0 ? f : (cn + "#" + i);
                    string lMat;
                    if (!leafMatCache.TryGetValue(mKey, out lMat)) {
                        lMat = "";
                        try {
                            object lDoc = occ.OccurrenceDocument;
                            if (lDoc != null) {
                                string lm, ls, lh, lp, lc;
                                ReadModelProperties(lDoc, out lm, out ls, out lh, out lp, out lc);
                                lMat = (lm ?? "").Trim();
                            }
                        } catch { }
                        leafMatCache[mKey] = lMat;
                    }
                    if (!string.IsNullOrEmpty(lMat)) af.ChildMaterials.Add(lMat);
                }
            }
        }

        // 实测三维实体截面尺寸与壁厚校核（解决设计师借用「方形型钢 F 40×40×3.par」改草图为 60×60×4 却未改子零件文件名导致错标「使用40*40*3方管焊接」的问题）
        static string ResolveVerifiedMemberSectionToken(A.Occurrence occ, string filePath, string compName, string nameToken, bool isSteelTube, Dictionary<string, string> cache){
            string key = (isSteelTube ? "S|" : "A|") + (!string.IsNullOrEmpty(filePath) ? filePath : (compName ?? ""));
            string cached;
            if (cache != null && key.Length > 2 && cache.TryGetValue(key, out cached)) {
                return cached.Length > 0 ? cached : (nameToken ?? "");
            }
            string measured = "";
            try {
                object lDoc = occ != null ? occ.OccurrenceDocument : null;
                if (lDoc != null) measured = MeasureActualSectionToken(lDoc, nameToken ?? "", isSteelTube);
            } catch { }
            if (cache != null && key.Length > 2) cache[key] = measured;
            return measured.Length > 0 ? measured : (nameToken ?? "");
        }

        static string MeasureActualSectionToken(object leafDoc, string fallbackToken, bool isSteelTube){
            var bodies = new List<G.Body>(Bodies(leafDoc));
            if (bodies.Count == 0) return "";
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
            double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            double totalVolMm3 = 0;
            var axisPlanes = new[] { new List<double>(), new List<double>(), new List<double>() };
            foreach (var b in bodies) {
                try {
                    Array lo = new double[3], hi = new double[3];
                    b.GetExactRange(ref lo, ref hi);
                    x0 = Math.Min(x0, Convert.ToDouble(lo.GetValue(0)));
                    y0 = Math.Min(y0, Convert.ToDouble(lo.GetValue(1)));
                    z0 = Math.Min(z0, Convert.ToDouble(lo.GetValue(2)));
                    x1 = Math.Max(x1, Convert.ToDouble(hi.GetValue(0)));
                    y1 = Math.Max(y1, Convert.ToDouble(hi.GetValue(1)));
                    z1 = Math.Max(z1, Convert.ToDouble(hi.GetValue(2)));
                    double vol = Math.Abs(b.Volume);
                    if (!double.IsNaN(vol) && !double.IsInfinity(vol)) totalVolMm3 += vol * 1e9;
                    if (isSteelTube) {
                        G.Faces faces = (G.Faces)b.get_Faces(G.FeatureTopologyQueryTypeConstants.igQueryAll);
                        foreach (G.Face f in faces) {
                            var pl = f.Geometry as G.Plane;
                            if (pl == null) continue;
                            Array pp = new double[3], nn = new double[3];
                            pl.GetPlaneData(ref pp, ref nn);
                            int a = AxisOf(nn);
                            if (a >= 0) axisPlanes[a].Add(Convert.ToDouble(pp.GetValue(a)));
                        }
                    }
                } catch { }
            }
            if (x0 >= x1 || y0 >= y1 || z0 >= z1) return "";
            double[] mins = { x0, y0, z0 };
            double[] maxs = { x1, y1, z1 };
            double[] spansMm = { (x1 - x0) * 1000.0, (y1 - y0) * 1000.0, (z1 - z0) * 1000.0 };
            int[] idx = { 0, 1, 2 };
            Array.Sort(idx, (u, v) => spansMm[u].CompareTo(spansMm[v]));
            double s0 = spansMm[idx[0]], s1 = spansMm[idx[1]], s2 = spansMm[idx[2]];
            if (s0 < 12.0 || s1 > 260.0 || s2 < Math.Max(45.0, s1 * 1.35)) return "";
            int aMm = (int)Math.Round(s0);
            int bMm = (int)Math.Round(s1);
            if (!isSteelTube) {
                if (!string.IsNullOrEmpty(fallbackToken)) {
                    var ps = fallbackToken.Split('*');
                    double fa, fb;
                    if (ps.Length >= 2
                        && double.TryParse(ps[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fa)
                        && double.TryParse(ps[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fb)) {
                        double fMin = Math.Min(fa, fb), fMax = Math.Max(fa, fb);
                        if (Math.Abs(fMin - aMm) <= 1.5 && Math.Abs(fMax - bMm) <= 1.5) return fallbackToken;
                    }
                }
                return aMm.ToString(System.Globalization.CultureInfo.InvariantCulture) + "*" + bMm.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            // 方管/矩管：测量真实壁厚（优先取横截面内腔对称平行平面距外壁距离，兜底按实心横截面积反解）
            double wallMm = 0;
            var wallCands = new List<double>();
            foreach (int ca in new[] { idx[0], idx[1] }) {
                var distinct = DrawingPlan.Distinct(axisPlanes[ca], 2e-5);
                if (distinct.Count < 4) continue;
                double outerLo = mins[ca], outerHi = maxs[ca];
                double maxWall = Math.Min(s0, s1) * 0.25;
                foreach (double p in distinct) {
                    double dLo = (p - outerLo) * 1000.0;
                    if (dLo >= 0.9 && dLo <= maxWall) {
                        bool hasSymHi = distinct.Any(q => Math.Abs(((outerHi - q) * 1000.0) - dLo) <= 0.25);
                        if (hasSymHi) wallCands.Add(dLo);
                    }
                }
            }
            if (wallCands.Count > 0) {
                wallMm = Math.Round(wallCands.OrderBy(w => w).ElementAt(wallCands.Count / 2) * 2.0) / 2.0;
            } else if (totalVolMm3 > 100.0 && s2 > 10.0) {
                double areaMm2 = totalVolMm3 / s2;
                double sumAB = s0 + s1;
                double disc = sumAB * sumAB - 4.0 * areaMm2;
                if (disc > 0 && areaMm2 < s0 * s1 * 0.72) {
                    double tEst = (sumAB - Math.Sqrt(disc)) / 4.0;
                    if (tEst >= 0.9 && tEst <= Math.Min(s0, s1) * 0.25) {
                        wallMm = Math.Round(tEst * 2.0) / 2.0;
                    }
                }
            }
            if (wallMm < 0.9) {
                if (!string.IsNullOrEmpty(fallbackToken)) {
                    var ps = fallbackToken.Split('*');
                    double fa, fb;
                    if (ps.Length >= 3
                        && double.TryParse(ps[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fa)
                        && double.TryParse(ps[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fb)
                        && Math.Abs(Math.Min(fa, fb) - aMm) <= 1.5 && Math.Abs(Math.Max(fa, fb) - bMm) <= 1.5) {
                        return fallbackToken;
                    }
                }
                return "";
            }
            string tStr = Math.Abs(wallMm - Math.Round(wallMm)) < 0.05
                ? ((int)Math.Round(wallMm)).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : wallMm.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            return aMm.ToString(System.Globalization.CultureInfo.InvariantCulture) + "*" + bMm.ToString(System.Globalization.CultureInfo.InvariantCulture) + "*" + tStr;
        }

        // 读取钣金件料厚（毫米）：优先读天工钣金变量表的 Material Thickness / 料厚，失败时回退最小轴尺寸
        static double ReadSheetThicknessMm(object document, ModelFacts f){
            try {
                dynamic vars = ((dynamic)document).Variables;
                if (vars != null) {
                    foreach (var vName in new[] { "Material Thickness", "MaterialThickness", "材料厚度", "料厚", "Thickness" }) {
                        try {
                            dynamic v = vars.Item(vName);
                            if (v != null) {
                                double val = Math.Abs(Convert.ToDouble(v.Value)) * 1000.0;
                                if (val >= 0.1 && val <= 40.0) return Math.Round(val, 2);
                            }
                        } catch { }
                    }
                }
            } catch { }
            if (f != null && f.Size != null && f.Size.Length >= 3) {
                double m = Math.Min(f.Size[0], Math.Min(f.Size[1], f.Size[2])) * 1000.0;
                if (m >= 0.1 && m <= 30.0) return Math.Round(m, 2);
            }
            return 0;
        }

        // 收集钣金折弯内圆角半径（凹圆柱面但不是整圆孔：圆弧边扫角 < 190° 且轴向弯边长度 ≥ 4mm），供厚板刨槽折弯红线检测
        static void CollectSheetBendRadius(G.Face face, double radiusM, int axis, ModelFacts f){
            double rMm = Math.Round(radiusM * 1000.0, 2);
            if (rMm < 0.15 || rMm > 30.0) return;
            try {
                bool hasFullCircle = false, hasArc = false;
                foreach (G.Edge e in (G.Edges)face.Edges) {
                    if (e.Geometry is G.Circle) {
                        bool closed = true;
                        try { closed = e.IsClosed; } catch { }
                        if (closed) { hasFullCircle = true; break; }
                        hasArc = true;
                    }
                }
                if (hasFullCircle || !hasArc) return;
                Array lo = new double[3], hi = new double[3];
                face.GetExactRange(ref lo, ref hi);
                double span = 0;
                if (axis >= 0 && axis <= 2) {
                    span = Math.Abs(Convert.ToDouble(hi.GetValue(axis)) - Convert.ToDouble(lo.GetValue(axis)));
                } else {
                    for (int k = 0; k < 3; k++) span = Math.Max(span, Math.Abs(Convert.ToDouble(hi.GetValue(k)) - Convert.ToDouble(lo.GetValue(k))));
                }
                if (span < 0.004) return;
                if (!f.BendInnerRadiiMm.Any(x => Math.Abs(x - rMm) < 0.05)) f.BendInnerRadiiMm.Add(rMm);
            } catch { }
        }

        // 回转体 / 销子端部的 45° 锥面外倒角（如 02-029 销底 C1）：记录精确倒角边长供 DropNearOutline 过滤掉紧贴 0 的 1mm 坐标线
        static void ConeChamfer(G.Face face, G.Cone cone, ModelFacts f){
            try {
                Array bp = new double[3], ax = new double[3]; double rr, ang; bool exp;
                cone.GetConeData(ref bp, ref ax, out rr, out ang, out exp);
                int a = AxisOf(ax); if (a < 0) return;
                if (Math.Abs(Math.Abs(ang) - Math.PI / 4) > 0.05) return;
                Array lo = new double[3], hi = new double[3]; face.GetExactRange(ref lo, ref hi);
                double leg = Math.Abs(Convert.ToDouble(hi.GetValue(a)) - Convert.ToDouble(lo.GetValue(a)));
                if (leg > 0.006 || leg < 1e-5) return;
                f.Chamfers.Add(Math.Round(leg * 1000, 2));
                for (int i = 0; i < 3; i++) f.AddEdgeOffset(i, leg);
            } catch { }
        }

        // 倒角面：法向在两个轴之间 45°、窄（常规 ≤6mm；外轮廓正交角大倒角如 4-C10 放宽到 ≤15mm 且不超短边 28%）。记下边长（C 几）
        static void Chamfer(G.Face face, Array n, double[] range, ModelFacts f){
            try {
                double[] v = { Math.Abs(Convert.ToDouble(n.GetValue(0))), Math.Abs(Convert.ToDouble(n.GetValue(1))), Math.Abs(Convert.ToDouble(n.GetValue(2))) };
                int big = 0; for (int i = 0; i < 3; i++) if (v[i] > 0.2) big++;
                if (big != 2) return;
                int i1 = -1, i2 = -1; for (int i = 0; i < 3; i++) if (v[i] > 0.2) { if (i1 < 0) i1 = i; else i2 = i; }
                if (Math.Abs(v[i1] - v[i2]) > 0.02) return;   // 不是 45°
                Array a = new double[3], b = new double[3]; face.GetExactRange(ref a, ref b);
                double a1 = Convert.ToDouble(a.GetValue(i1)), b1 = Convert.ToDouble(b.GetValue(i1));
                double a2 = Convert.ToDouble(a.GetValue(i2)), b2 = Convert.ToDouble(b.GetValue(i2));
                double e1 = Math.Abs(b1 - a1), e2 = Math.Abs(b2 - a2);
                double leg = Math.Min(e1, e2);
                if (leg < 1e-5 || leg > 0.015 + 1e-6) return;
                if (leg > 0.006) {
                    if (Math.Abs(e1 - e2) > 2e-4) return;
                    if (leg > 0.28 * Math.Min(f.Size[i1], f.Size[i2])) return;
                    if (range == null || range.Length < 6) return;
                    double rLo1 = Math.Min(range[i1], range[i1 + 3]), rHi1 = Math.Max(range[i1], range[i1 + 3]);
                    double rLo2 = Math.Min(range[i2], range[i2 + 3]), rHi2 = Math.Max(range[i2], range[i2 + 3]);
                    bool onOuter1 = Math.Abs(Math.Min(a1, b1) - rLo1) <= 2e-4 || Math.Abs(Math.Max(a1, b1) - rHi1) <= 2e-4;
                    bool onOuter2 = Math.Abs(Math.Min(a2, b2) - rLo2) <= 2e-4 || Math.Abs(Math.Max(a2, b2) - rHi2) <= 2e-4;
                    if (!onOuter1 || !onOuter2) return;
                }
                f.Chamfers.Add(Math.Round(leg * 1000, 2));
                f.AddEdgeOffset(i1, leg); f.AddEdgeOffset(i2, leg);
            } catch { }
        }

        // 外棱倒圆（凸的四分之一圆柱面，半径 ≤ 6mm）：和倒角一样，它在视图里留下一条离外形 r 的切线，不该当台阶标。
        // 钣金件（.psm）的折弯外圆角本身是结构折弯（外半径 R = 内半径 + 板厚 > 板厚），绝不能写入 EdgeTol/EdgeOffsets，否则会把折弯内壁的板厚尺寸整个抹掉。
        static void EdgeRound(G.Face face, G.Cylinder cyl, ModelFacts f){
            if (f.SheetMetal) return;
            try {
                Array bp = new double[3], ax = new double[3]; double r; cyl.GetCylinderData(ref bp, ref ax, out r);
                if (r > 0.006 || r < 1e-5) return;
                int a = AxisOf(ax); if (a < 0) return;
                Array lo = new double[3], hi = new double[3]; face.GetExactRange(ref lo, ref hi);
                for (int i = 0; i < 3; i++) { if (i == a) continue; if (Math.Abs(Convert.ToDouble(hi.GetValue(i)) - Convert.ToDouble(lo.GetValue(i))) > r * 1.05) return; }
                f.Rounds.Add(Math.Round(r * 1000, 2));
                for (int i = 0; i < 3; i++) if (i != a) f.AddEdgeOffset(i, r);
            } catch { }
        }

        // 检查零件/钣金文档是否至少有一个有效设计实体（用于拦截空模型/损坏模型，防止生成空白 10:1 图纸）
        public static bool HasGeometry(object document){
            if (document == null) return false;
            foreach (var b in Bodies(document)) return true;
            return false;
        }

        // ---- 孔（给孔标注用） ----
        // 凹圆柱面按轴线归成孔：同一根轴线上半径最小的那段是孔本身，更大的是沉孔；
        // 一端连着同轴收敛锥面（钻尖）或者一块和孔差不多大的端面（平底）= 盲孔，深度 = 孔那段圆柱的长度；
        // 一端连着向外扩口的同轴锥面（锥口半径明显大于孔径）= 锥形沉孔（不能误当钻尖封底），同步记录锥口半径与锥角。
        // 孔特征（含插件「多孔合一」的输入孔）上能读到规格的，按轮廓里孔心的位置挂上去：螺纹规格、螺纹深度、沉孔/锥沉尺寸都用它的。
        public static List<ModelHole> Holes(object document){
            var cyls = new List<ModelHole>();
            foreach (var body in Bodies(document)) {
                G.Faces faces;
                try { faces = (G.Faces)body.get_Faces(G.FeatureTopologyQueryTypeConstants.igQueryAll); } catch { continue; }
                foreach (G.Face face in faces) {
                    G.Cylinder cyl = null; try { cyl = face.Geometry as G.Cylinder; } catch { }
                    if (cyl == null) continue;
                    bool hole; try { hole = face.IsParamReversed; } catch { continue; }
                    if (!hole) continue;
                    Array bp = new double[3], ax = new double[3]; double r = 0;
                    try { cyl.GetCylinderData(ref bp, ref ax, out r); } catch { continue; }
                    V3 axis; try { axis = V3.From(ax).Unit(); } catch { continue; }
                    double lo, hi; if (!Extent(face, V3.From(bp), axis, out lo, out hi)) continue;
                    var seg = new ModelHole { Point = V3.From(bp), Axis = axis, Radius = r, Lo = lo, Hi = hi };
                    double csRLo, csALo, csRHi, csAHi;
                    seg.BlindLo = InspectEnd(face, axis, r, V3.From(bp) + axis * lo, out csRLo, out csALo);
                    seg.BlindHi = InspectEnd(face, axis, r, V3.From(bp) + axis * hi, out csRHi, out csAHi);
                    if (csRHi > csRLo) { seg.CsRadius = csRHi; seg.CsAngle = csAHi; }
                    else if (csRLo > 0) { seg.CsRadius = csRLo; seg.CsAngle = csALo; }
                    cyls.Add(seg);
                }
            }
            var holes = ModelHole.Merge(cyls);
            try { AttachSpecs(document, holes); } catch (Exception e) { Log.Write("DrawingHoleSpecs", e); }
            return holes;
        }

        // 圆柱面沿轴线的范围（相对 Point 的参数）：用面上的圆边圆心
        static bool Extent(G.Face face, V3 p, V3 axis, out double lo, out double hi){
            lo = double.MaxValue; hi = double.MinValue;
            try {
                foreach (G.Edge e in (G.Edges)face.Edges) {
                    var c = e.Geometry as G.Circle; if (c == null) continue;
                    Array cp = new double[3]; c.GetCenterPoint(ref cp);
                    double t = (V3.From(cp) - p).Dot(axis);
                    lo = Math.Min(lo, t); hi = Math.Max(hi, t);
                }
            } catch { }
            if (hi - lo <= 1e-6) {
                try {
                    Array a = new double[3], b = new double[3];
                    face.GetExactRange(ref a, ref b);
                    int domAx = AxisOf(new double[] { axis.X, axis.Y, axis.Z });
                    if (domAx >= 0) {
                        double p0 = domAx == 0 ? p.X : (domAx == 1 ? p.Y : p.Z);
                        double sg = (domAx == 0 ? axis.X : (domAx == 1 ? axis.Y : axis.Z)) >= 0 ? 1.0 : -1.0;
                        double t1 = (Convert.ToDouble(a.GetValue(domAx)) - p0) * sg;
                        double t2 = (Convert.ToDouble(b.GetValue(domAx)) - p0) * sg;
                        lo = Math.Min(lo, Math.Min(t1, t2));
                        hi = Math.Max(hi, Math.Max(t1, t2));
                    } else {
                        double t1 = (V3.From(a) - p).Dot(axis), t2 = (V3.From(b) - p).Dot(axis);
                        lo = Math.Min(lo, Math.Min(t1, t2));
                        hi = Math.Max(hi, Math.Max(t1, t2));
                    }
                } catch { if (lo > hi) return false; }
            }
            return hi - lo > 1e-7;
        }

        // 这一端是不是封口（返回 true），同时识别向外扩口的锥形沉孔（csRadius/csAngle）：
        //   · 向内收敛的同轴凹锥面（锥面最大圆边半径 ≤ r）= 钻尖封底 → 返回 true；
        //   · 向外扩口的同轴凹锥面（最大圆边半径 > r + 0.1mm）= 锥形沉孔或孔口倒角，不是封底！扩口增量 ≥ 0.8mm 记为锥沉孔；
        //   · 垂直于轴、整块面落在孔圆内的平面 = 平底封口 → 返回 true。
        static bool InspectEnd(G.Face face, V3 axis, double r, V3 at, out double csRadius, out double csAngle){
            csRadius = 0; csAngle = 0;
            try {
                foreach (G.Edge e in (G.Edges)face.Edges) {
                    var c = e.Geometry as G.Circle; if (c == null) continue;
                    Array cp = new double[3]; c.GetCenterPoint(ref cp);
                    if ((V3.From(cp) - at).Length > 1e-5) continue;
                    int n; Array fs = new object[0]; e.GetFaces(out n, ref fs);
                    foreach (object o in fs) {
                        var f = o as G.Face; if (f == null || f.ID == face.ID) continue;
                        object g = f.Geometry;
                        var cone = g as G.Cone;
                        if (cone != null) {
                            Array p = new double[3], a = new double[3]; double rr, ang; bool exp; cone.GetConeData(ref p, ref a, out rr, out ang, out exp);
                            if (Math.Abs(Math.Abs(V3.From(a).Unit().Dot(axis)) - 1) < 1e-4 && f.IsParamReversed) {
                                double maxEdgeR = 0;
                                try {
                                    foreach (G.Edge ce in (G.Edges)f.Edges) {
                                        var cc = ce.Geometry as G.Circle;
                                        if (cc != null && cc.Radius > maxEdgeR) maxEdgeR = cc.Radius;
                                    }
                                } catch { }
                                if (maxEdgeR > r + 1e-4) {
                                    // 外扩锥面（锥形沉孔或孔口倒角）：绝不是盲孔封底
                                    if (maxEdgeR - r >= 0.0008 && maxEdgeR > csRadius) {
                                        csRadius = maxEdgeR;
                                        double deg = Math.Abs(ang) * 2.0 * 180.0 / Math.PI;
                                        csAngle = deg > 1 && deg < 179 ? Math.Round(deg, 1) : 90;
                                    }
                                    continue;
                                }
                                return true;
                            }
                        }
                        var pl = g as G.Plane;
                        if (pl != null) {
                            Array p = new double[3], nn = new double[3]; pl.GetPlaneData(ref p, ref nn);
                            // 平底 = 一块圆盘：整块面都在孔的圆里（外接框不超过直径）。台阶环面（沉孔底）外圈比孔大，不算封口
                            if (Math.Abs(Math.Abs(V3.From(nn).Unit().Dot(axis)) - 1) < 1e-4 && DiskWithin(f, at, axis, r)) return true;
                        }
                    }
                }
            } catch { }
            return false;
        }

        static bool DiskWithin(G.Face f, V3 center, V3 axis, double r){
            try {
                // 沉孔/台阶孔底部的环形肩面（外径 R = r、内有通孔 r_in）外接框同样是 [-r, +r]，但面积远小于实心圆盘 πr²；
                // 必须校验平面面积接近完整实心圆盘（≥ 94% πr²），防止把 Ø28/Ø22 台阶环面误判为盲孔平底封口而拆断台阶孔剖视。
                double area = 0;
                try { area = Math.Abs(f.Area); } catch { }
                if (area > 1e-12 && area < Math.PI * r * r * 0.94) return false;
                Array a = new double[3], b = new double[3]; f.GetExactRange(ref a, ref b);
                var lo = V3.From(a); var hi = V3.From(b);
                // 轴对齐的外框：垂直于轴的两个方向上半宽不超过 r（留 1% 余量）
                for (int i = 0; i < 3; i++) {
                    double ax = Math.Abs(i == 0 ? axis.X : i == 1 ? axis.Y : axis.Z); if (ax > 0.9) continue;
                    double c = i == 0 ? center.X : i == 1 ? center.Y : center.Z, l = i == 0 ? lo.X : i == 1 ? lo.Y : lo.Z, h = i == 0 ? hi.X : i == 1 ? hi.Y : hi.Z;
                    if (c - l > r * 1.01 + 1e-6 || h - c > r * 1.01 + 1e-6) return false;
                }
                return true;
            } catch { return false; }
        }

        // 孔特征的规格挂到几何孔上：按孔心落在孔轴线上（径向 ≤ 0.05mm）、轴向靠近该孔段、且孔径与规格相容。
        // 原因（2026-11-21 实测 02-015 / 02-023）：
        //   1. 只判无限长轴线会把一个凸缘上的螺纹孔误挂到另一侧同轴过孔（Ø5.5 / Ø6.6）上，导致过孔被误标成 M5 / M6；
        //   2. 阵列 / 镜像出来的孔不在种子孔的 Profile 里，挂完后把同规格同深的几何孔同步补上，避免标引线落到阵列实例上丢规格。
        static void AttachSpecs(object document, List<ModelHole> holes){
            if (holes.Count == 0) return;
            dynamic models = ((dynamic)document).Models;
            int nm = (int)models.Count;
            bool hasPatternOrMirror = false;
            for (int i = 1; i <= nm; i++) {
                P.Model model = models.Item(i);
                try { if (model.Patterns.Count > 0) hasPatternOrMirror = true; } catch { hasPatternOrMirror = true; }
                try { if (((dynamic)model).MirrorCopies.Count > 0) hasPatternOrMirror = true; } catch { }
                try { if (((dynamic)model).MirrorParts.Count > 0) hasPatternOrMirror = true; } catch { }
                var list = new List<P.Hole>();
                try { foreach (P.Hole h in model.Holes) list.Add(h); } catch { }
                try { foreach (P.UserDefinedPattern u in model.UserDefinedPatterns) list.AddRange(HoleCombine.Inputs(u)); } catch { }
                foreach (var h in list) {
                    // 跳过已抑制或报错失效的孔特征，避免历史废孔规格串配到现存同位光孔上
                    try { if (h.Suppress) continue; } catch { }
                    try { object stD; if ((int)h.GetStatusEx(out stD) == (int)P.FeatureStatusConstants.igFeatureFailed) continue; } catch { }
                    HoleSpec spec; bool through;
                    try { spec = HoleEditCad.ReadSpec(h, out through); } catch { continue; }
                    int np; Array profs = new object[0];
                    try { h.GetProfiles(out np, ref profs); } catch { continue; }
                    foreach (object po in profs) {
                        var prof = po as P.Profile; if (prof == null) continue;
                        int nh = 0; try { nh = prof.Holes2d.Count; } catch { }
                        for (int k = 1; k <= nh; k++) {
                            try {
                                double x2, y2, x, y, z; prof.Holes2d.Item(k).GetCenterPoint(out x2, out y2); prof.Convert2DCoordinate(x2, y2, out x, out y, out z);
                                var c = new V3(x, y, z);
                                foreach (var mh in holes) {
                                    if (mh.Spec != null || !mh.OnAxis(c, 5e-5)) continue;
                                    if (!SpecMatchesHole(mh, c, spec, through)) continue;
                                    mh.Spec = spec;
                                }
                            } catch { }
                        }
                    }
                }
            }
            // 仅当模型中确实存在阵列 / 镜像特征时，才将种子孔规格传播给同轴向、同径、同沉孔/锥沉、同深的未匹配几何孔，
            // 并完整校验 ThreadFull / ThreadDepth / 沉孔 / 锥沉 冲突，防止拉伸切除的 Ø5 销孔被同件的 M6 底孔误污染。
            if (!hasPatternOrMirror) return;
            foreach (var mh in holes) {
                if (mh.Spec != null) continue;
                HoleSpec shared = null; bool conflict = false;
                foreach (var src in holes) {
                    if (src.Spec == null) continue;
                    if (src.Through != mh.Through) continue;
                    if (Math.Abs(src.Axis.Dot(mh.Axis)) < 0.999) continue;
                    if (Math.Abs(src.Radius - mh.Radius) > 1e-5) continue;
                    if (Math.Abs(src.CbRadius - mh.CbRadius) > 1e-5) continue;
                    if (Math.Abs(src.CbDepth - mh.CbDepth) > 3e-4) continue;
                    if (Math.Abs(src.CsRadius - mh.CsRadius) > 1e-5) continue;
                    if (!mh.Through && Math.Abs(src.Depth - mh.Depth) > 3e-4) continue;
                    if (shared == null) shared = src.Spec;
                    else if (!SameHoleSpec(shared, src.Spec)) { conflict = true; break; }
                }
                if (shared != null && !conflict) mh.Spec = shared;
            }
        }

        static bool SameHoleSpec(HoleSpec a, HoleSpec b){
            if (a.Kind != b.Kind) return false;
            if (!string.Equals(a.ThreadSize ?? "", b.ThreadSize ?? "", StringComparison.OrdinalIgnoreCase)) return false;
            if (Math.Abs(a.Depth - b.Depth) > 0.05) return false;
            if (a.ThreadFull != b.ThreadFull) return false;
            if (!a.ThreadFull && Math.Abs(a.ThreadDepth - b.ThreadDepth) > 0.05) return false;
            if (Math.Abs(a.CounterboreDiameter - b.CounterboreDiameter) > 0.05) return false;
            if (Math.Abs(a.CounterboreDepth - b.CounterboreDepth) > 0.05) return false;
            if (Math.Abs(a.CountersinkDiameter - b.CountersinkDiameter) > 0.05) return false;
            if (Math.Abs(a.CountersinkAngle - b.CountersinkAngle) > 0.5) return false;
            return true;
        }

        static bool SpecMatchesHole(ModelHole mh, V3 profilePt, HoleSpec spec, bool specThrough){
            if (mh == null || spec == null) return false;
            // 1. 轴向范围校验：草图点位于孔的端面附近（留 3mm 余量兼容孔口倒角 / 偏移面）
            double minLo = mh.Lo, maxHi = mh.Hi;
            foreach (var sg in mh.Segments) { if (sg.Lo < minLo) minLo = sg.Lo; if (sg.Hi > maxHi) maxHi = sg.Hi; }
            double t = (profilePt - mh.Point).Dot(mh.Axis);
            if (t < minLo - 0.003 || t > maxHi + 0.003) return false;
            // 2. 孔径与沉孔/锥沉校验：螺纹孔的几何孔径必须严格小于螺纹公称直径（避免过孔 Ø5.5 / Ø6.6 被错认成 M5 / M6）
            double diaMm = mh.Radius * 2000.0;
            if (spec.Kind == HoleKind.Tapped && spec.ThreadSize.Length > 0) {
                return DrawingStyleRules.IsNominalTappedDiameter(diaMm, spec.ThreadSize);
            }
            if (spec.Kind == HoleKind.Countersink && spec.CountersinkDiameter > 0 && mh.CsRadius > 0) {
                if (Math.Abs(mh.CsRadius * 2000.0 - spec.CountersinkDiameter) > 0.5) return false;
            }
            if (spec.HoleDiameter > 0) {
                bool diaOk = Math.Abs(diaMm - spec.HoleDiameter) <= 0.35
                    || (mh.CbRadius > 0 && spec.CounterboreDiameter > 0 && Math.Abs(mh.CbRadius * 2000.0 - spec.CounterboreDiameter) <= 0.35);
                if (!diaOk) return false;
            }
            // 3. 盲孔 / 通孔一致性：盲孔特征绝不挂到贯通孔上（贯通特征可能打在厚板上被截断成盲孔，故只防盲→通串配）
            if (!specThrough && mh.Through) return false;
            return true;
        }

        static int AxisOf(Array n){
            for (int a = 0; a < 3; a++) if (Math.Abs(Convert.ToDouble(n.GetValue(a))) >= AxisCos) return a;
            return -1;
        }

        static IEnumerable<G.Body> Bodies(object document){
            var list = new List<G.Body>();
            try {
                dynamic models = ((dynamic)document).Models;
                int n = (int)models.Count;
                for (int i = 1; i <= n; i++) { try { var b = (G.Body)models.Item(i).Body; if (b != null) list.Add(b); } catch { } }
            } catch (Exception e) { Log.Write("DrawingModelRead.Bodies", e); }
            return list;
        }
    }
}
