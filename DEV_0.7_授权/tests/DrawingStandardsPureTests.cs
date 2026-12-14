using System;
using System.Collections.Generic;
using System.Linq;

namespace TianGongCadSuite {
    // Wave 4 绘图规范与工艺自查纯逻辑测试（参考 CQHQC/my-cad-standards，零 CAD/WinForms 依赖）：
    //   1. 材料大类与零件工艺类别识别（碳钢/模具钢/弹簧钢/SUS303/铝/铝型材/非金属、薄厚钣金/焊接骨架/大底板）；
    //   2. 剖切字母 A-A / 基准字母 B / 向视图字母 C 防重名分配器 + 局部放大罗马数字 I/II/III + 参数化形位公差框；
    //   3. 薄板 t≤2mm 与铝型材防误套「未注倒角 C1」、型材框架屏蔽自动中心线；
    //   4. 材料与跨距感知的定位销公差门控（非金属/钣金跳过金属 0.03、>1500mm 大跨距与焊接骨架放宽至 H8+Ø0.1、非金属 g6→f8）；
    //   5. 完整 ISO 286 优先配合表（H7/H8/J7/G7/k6/g6/h6/js6/m6/f6/f7/f8/e8）与 3 位小数格式化 + 细牙螺纹底孔解析；
    //   6. 盲螺纹退刀余量、铝件 1.8d 旋合深、非金属镶牙套、盲孔剩余壁厚、厚板 t≥4mm 刨槽折弯红线审计；
    //   7. 材料×热处理×表面处理自洽性红线（Cr12MoV+化学镍、65Mn+HRC58、SUS303+焊接、Q235+淬火、电泳+精密配合、铝型材>6m）；
    //   8. 变更(-A/-B)与返修(-G1/-G2)文件名识别、按工艺大类生成技术要求、图面交付门禁（错误: 没有参考 / 路径泄露 / 模板脏词）。
    public static class DrawingStandardsPureTests {
        static void Check(bool cond, string msg){
            if (!cond) throw new Exception("DrawingStandardsPureTests FAIL: " + msg);
        }

        public static void Run(){
            TestMaterialAndProcessClassification();
            TestLetterAllocatorAndParameterizedGdt();
            TestChamferAndCenterMarkPolicies();
            TestMaterialAndSpanToleranceGating();
            TestIso286AndFineThreadDrill();
            TestTappedHoleAndSheetMetalAudits();
            TestMaterialAndSurfaceRedLines();
            TestRevisionTechReqsAndDeliveryGate();
            TestWave5FrameOpenSlotAndObtuseRules();
            TestWave6ReviewFixesAndEdgeCases();
            TestWave7Round2FixesAndEdgeCases();
            TestWave8Round2ReviewBreakAndFix();
            TestWave9Round3ReviewFixes();
            Console.WriteLine("DrawingStandardsPureTests ALL PASSED");
        }

        static void TestMaterialAndProcessClassification(){
            Check(DrawingStandardsRules.ClassifyMaterial("Cr12MoV") == DrawingMaterialFamily.ToolSteel, "Cr12MoV -> ToolSteel");
            Check(DrawingStandardsRules.ClassifyMaterial("SKD11") == DrawingMaterialFamily.ToolSteel, "SKD11 -> ToolSteel");
            Check(DrawingStandardsRules.ClassifyMaterial("65Mn") == DrawingMaterialFamily.SpringSteel, "65Mn -> SpringSteel");
            Check(DrawingStandardsRules.ClassifyMaterial("SUS303") == DrawingMaterialFamily.FreeCutStainless, "SUS303 -> FreeCutStainless");
            Check(DrawingStandardsRules.ClassifyMaterial("SUS304") == DrawingMaterialFamily.StainlessSteel, "SUS304 -> StainlessSteel");
            Check(DrawingStandardsRules.ClassifyMaterial("5083") == DrawingMaterialFamily.Aluminum, "5083 -> Aluminum");
            Check(DrawingStandardsRules.ClassifyMaterial("6063-T5") == DrawingMaterialFamily.AluminumProfile, "6063 -> AluminumProfile");
            Check(DrawingStandardsRules.ClassifyMaterial("POM白色") == DrawingMaterialFamily.NonMetal, "POM -> NonMetal");
            Check(DrawingStandardsRules.ClassifyMaterial("PA6G") == DrawingMaterialFamily.NonMetal, "PA6G -> NonMetal");
            Check(DrawingStandardsRules.ClassifyMaterial("Q235-B") == DrawingMaterialFamily.CarbonSteel, "Q235 -> CarbonSteel");
            Check(DrawingStandardsRules.ClassifyMaterial("45#") == DrawingMaterialFamily.CarbonSteel, "45# -> CarbonSteel");

            // 焊接框架 vs 铝型材框架
            var frameFacts = new ModelFacts { PartKind = DrawingPartKind.ProfileFrame, Size = new[] { 1.94, 0.72, 0.35 } };
            Check(DrawingStandardsRules.ClassifyProcess(frameFacts, new DrawingMeta { FileStem = "02-007", Material = "Q235" }) == DrawingProcessCategory.Weldment,
                "steel ProfileFrame -> Weldment");
            Check(DrawingStandardsRules.ClassifyProcess(frameFacts, new DrawingMeta { FileStem = "铝框架01", Material = "6063-T5" }) == DrawingProcessCategory.AluminumProfileFrame,
                "6063 ProfileFrame -> AluminumProfileFrame");

            // 钣金分档：薄(≤2)、标准(2~4)、厚承重(≥4)
            var thinPsm = new ModelFacts { SheetMetal = true, SheetThicknessMm = 1.5, Size = new[] { 0.2, 0.1, 0.05 } };
            var stdPsm = new ModelFacts { SheetMetal = true, SheetThicknessMm = 3.0, Size = new[] { 0.2, 0.1, 0.05 } };
            var heavyPsm = new ModelFacts { SheetMetal = true, SheetThicknessMm = 5.0, Size = new[] { 0.3, 0.15, 0.08 } };
            Check(DrawingStandardsRules.ClassifyProcess(thinPsm, new DrawingMeta { Material = "SUS304" }) == DrawingProcessCategory.SheetMetalThin, "1.5mm sheet -> SheetMetalThin");
            Check(DrawingStandardsRules.ClassifyProcess(stdPsm, new DrawingMeta { Material = "Q235" }) == DrawingProcessCategory.SheetMetalStandard, "3.0mm sheet -> SheetMetalStandard");
            Check(DrawingStandardsRules.ClassifyProcess(heavyPsm, new DrawingMeta { Material = "Q235" }) == DrawingProcessCategory.SheetMetalHeavy, "5.0mm sheet -> SheetMetalHeavy");

            // 大底板 vs 非金属 vs 机加小件
            var bigPlate = new ModelFacts { Size = new[] { 0.80, 0.45, 0.025 } };
            Check(DrawingStandardsRules.ClassifyProcess(bigPlate, new DrawingMeta { Material = "5083" }) == DrawingProcessCategory.MachinedLargePlate, "800x450x25 plate -> MachinedLargePlate");
            var pomPart = new ModelFacts { Size = new[] { 0.08, 0.05, 0.02 } };
            Check(DrawingStandardsRules.ClassifyProcess(pomPart, new DrawingMeta { Material = "POM" }) == DrawingProcessCategory.NonMetal, "POM part -> NonMetal");
        }

        static void TestLetterAllocatorAndParameterizedGdt(){
            // 剖视占用 A → 基准顺延为 B → 向视图顺延为 C，绝不碰撞
            var alloc = new DrawingLetterAllocator();
            alloc.Reserve("A");
            string datum = alloc.AllocateDatum();
            Check(datum == "B", "when section A-A exists, primary datum must be B (got " + datum + ")");
            string aux1 = alloc.AllocateAuxiliaryView();
            Check(aux1 == "C", "first auxiliary view after A/B must be C (got " + aux1 + ")");

            // 跳过国标禁用字母 I / O / Q / X
            var alloc2 = new DrawingLetterAllocator();
            for (char c = 'A'; c <= 'H'; c++) alloc2.Reserve(c.ToString());
            Check(alloc2.AllocateDatum() == "J", "datum skips I -> J");
            Check(DrawingLetterAllocator.RomanNumeral(1) == "I" && DrawingLetterAllocator.RomanNumeral(3) == "III", "Roman numerals I..III");

            // 斜孔向视图与分配器联动
            var holes = new List<ModelHole> {
                new ModelHole { Point = new V3(0, 0, 0), Axis = new V3(0.7071, 0.7071, 0), Radius = 0.004 }
            };
            var obliques = DrawingWave2Rules.PlanObliqueViews(holes, new[] { 0.0, 0.0, 0.0, 0.2, 0.1, 0.05 }, alloc);
            Check(obliques.Count == 1 && obliques[0].Caption == "向视图 D", "oblique view uses next free letter D (got " + (obliques.Count > 0 ? obliques[0].Caption : "none") + ")");

            // 参数化形位公差框与 FrameHasDatum
            Check(DrawingTolerance.PositionFrameFor("0.03", "B") == "%PO%VB%DI0.03%VBB", "PositionFrameFor(0.03, B)");
            Check(DrawingTolerance.PositionFrameFor("0.1", "A") == "%PO%VB%DI0.1%VBA", "PositionFrameFor(0.1, A)");
            Check(DrawingTolerance.CoaxialityFrameFor("B") == "%CO%VB%DI0.02%VBB", "CoaxialityFrameFor(B)");
            Check(DrawingTolerance.FlatnessFrameFor("0.15") == "%FL%VB0.15", "FlatnessFrameFor(0.15)");
            Check(DrawingTolerance.FrameHasDatum("%CO%VB%DI0.03%VBB"), "FrameHasDatum recognizes datum B");
            Check(!DrawingTolerance.FrameHasDatum("%CO%VB%DI0.03"), "FrameHasDatum false when no datum");

            // 孔表分栏宽自动识别动态基准 B
            double tw, th;
            var chunks = DrawingWave2Rules.PlanHoleTableChunks(new List<HoleTableRow> {
                new HoleTableRow { Tag = "A1", SpecText = "Ø6 H7", IsPinHole = true, GdtFrame = DrawingTolerance.HoleTableCoaxialityFrameFor("B") }
            }, 0.20, out tw, out th);
            Check(chunks.Count == 1 && chunks[0].HasPinHole && chunks[0].ColWidths[4] >= 0.0279, "hole table gives wide 5th col for datum B frame");
        }

        static void TestChamferAndCenterMarkPolicies(){
            Check(DrawingStandardsRules.DefaultUndimensionedChamferMm(DrawingProcessCategory.SheetMetalThin, "A3", 1.5) == 0.0, "1.5mm thin sheet must NOT suppress C1");
            Check(DrawingStandardsRules.DefaultUndimensionedChamferMm(DrawingProcessCategory.AluminumProfileSingle, "A3", 40.0) == 0.0, "aluminum profile must NOT suppress C1");
            Check(DrawingStandardsRules.DefaultUndimensionedChamferMm(DrawingProcessCategory.MachinedSmall, "A3", 2.0) == 0.0, "2mm thin plate must NOT suppress C1");
            Check(DrawingStandardsRules.DefaultUndimensionedChamferMm(DrawingProcessCategory.MachinedSmall, "A4", 15.0) == 0.5, "A4 thick machined part skips C0.5");
            Check(DrawingStandardsRules.DefaultUndimensionedChamferMm(DrawingProcessCategory.MachinedLargePlate, "A3", 20.0) == 1.0, "A3 thick machined plate skips C1.0");

            Check(DrawingStandardsRules.ShouldSuppressAutoCenterMarks(DrawingProcessCategory.AluminumProfileFrame, false), "profile frame suppresses auto center marks");
            Check(DrawingStandardsRules.ShouldSuppressAutoCenterMarks(DrawingProcessCategory.AluminumProfileSingle, true), "single profile end view without tap suppresses auto center marks");
            Check(!DrawingStandardsRules.ShouldSuppressAutoCenterMarks(DrawingProcessCategory.AluminumProfileSingle, false), "single profile side view keeps hole center marks");
            Check(!DrawingStandardsRules.ShouldSuppressAutoCenterMarks(DrawingProcessCategory.MachinedSmall, false), "machined part keeps center marks");
        }

        static void TestMaterialAndSpanToleranceGating(){
            // 非金属跳过金属级 H7/0.03
            var pNonMetal = DrawingStandardsRules.ResolvePinTolerancePolicy(DrawingProcessCategory.NonMetal, DrawingMaterialFamily.NonMetal, 80, 120);
            Check(!pNonMetal.ApplyFit && !pNonMetal.ApplyPosition && pNonMetal.WarningNote.Contains("非金属"), "non-metal skips metal pin H7/0.03");

            // 钣金跳过自动 H7/0.03
            var pSheet = DrawingStandardsRules.ResolvePinTolerancePolicy(DrawingProcessCategory.SheetMetalStandard, DrawingMaterialFamily.CarbonSteel, 100, 200);
            Check(!pSheet.ApplyFit && pSheet.WarningNote.Contains("钣金"), "sheet metal skips auto H7/0.03");

            // >1500mm 大跨距 / 大焊接骨架禁止盲标 0.03，改 H8 + Ø0.1
            var pLong = DrawingStandardsRules.ResolvePinTolerancePolicy(DrawingProcessCategory.MachinedLargePlate, DrawingMaterialFamily.Aluminum, 1650, 1800);
            Check(pLong.ApplyFit && pLong.FitClass == "H8" && pLong.PositionTolMm == "0.1" && pLong.WarningNote.Contains("0.03"),
                ">1500mm span relaxes pin fit to H8 + 0.1");

            var pWeldBig = DrawingStandardsRules.ResolvePinTolerancePolicy(DrawingProcessCategory.Weldment, DrawingMaterialFamily.CarbonSteel, 900, 1940);
            Check(pWeldBig.FitClass == "H8" && pWeldBig.PositionTolMm == "0.1", "1940mm weldment relaxes pin fit to H8 + 0.1");

            // 常规机加小件保持 H7 + 0.03
            var pStd = DrawingStandardsRules.ResolvePinTolerancePolicy(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel, 120, 200);
            Check(pStd.ApplyFit && pStd.FitClass == "H7" && pStd.PositionTolMm == "0.03" && pStd.WarningNote.Length == 0, "standard small machined part keeps H7 + 0.03");

            // 非金属轴配合放宽 g6 -> f8, k6 -> ""
            Check(DrawingStandardsRules.AdjustFitForMaterial("g6", DrawingMaterialFamily.NonMetal) == "f8", "non-metal g6 -> f8");
            Check(DrawingStandardsRules.AdjustFitForMaterial("k6", DrawingMaterialFamily.NonMetal) == "", "non-metal k6 -> empty");
            Check(DrawingStandardsRules.AdjustFitForMaterial("k6", DrawingMaterialFamily.CarbonSteel) == "k6", "steel k6 unchanged");

            // 大底板 / 焊接骨架平面度
            Check(DrawingStandardsRules.LargeFaceFlatnessTolMm(DrawingProcessCategory.MachinedLargePlate, 800) == "0.1", "800mm plate flatness 0.1");
            Check(DrawingStandardsRules.LargeFaceFlatnessTolMm(DrawingProcessCategory.MachinedLargePlate, 1200) == "0.15", "1200mm plate flatness 0.15");
            Check(DrawingStandardsRules.LargeFaceFlatnessTolMm(DrawingProcessCategory.Weldment, 1940) == "0.2", "1940mm weldment flatness 0.2");
            Check(DrawingStandardsRules.LargeFaceFlatnessTolMm(DrawingProcessCategory.MachinedSmall, 150) == "", "small part no auto large flatness");
        }

        static void TestIso286AndFineThreadDrill(){
            double u, l;
            Check(DrawingTolerance.Iso286Deviation("H8", 20.0, out u, out l) && Math.Abs(u - 0.033) < 1e-6 && Math.Abs(l) < 1e-6, "Ø20 H8 = +0.033/0");
            Check(DrawingTolerance.Iso286Deviation("f7", 25.0, out u, out l) && Math.Abs(u + 0.020) < 1e-6 && Math.Abs(l + 0.041) < 1e-6, "Ø25 f7 = -0.020/-0.041");
            Check(DrawingTolerance.Iso286Deviation("f8", 25.0, out u, out l) && Math.Abs(u + 0.020) < 1e-6 && Math.Abs(l + 0.053) < 1e-6, "Ø25 f8 = -0.020/-0.053");
            Check(DrawingTolerance.Iso286Deviation("h6", 12.0, out u, out l) && Math.Abs(u) < 1e-6 && Math.Abs(l + 0.011) < 1e-6, "Ø12 h6 = 0/-0.011");
            Check(DrawingTolerance.Iso286Deviation("m6", 20.0, out u, out l) && Math.Abs(u - 0.021) < 1e-6 && Math.Abs(l - 0.008) < 1e-6, "Ø20 m6 = +0.021/+0.008");
            Check(DrawingTolerance.FormatLimitDeviation3(0.012) == "+0.012", "FormatLimitDeviation3 +0.012");
            Check(DrawingTolerance.FormatLimitDeviation3(-0.05) == "-0.050", "FormatLimitDeviation3 -0.050");
            Check(DrawingTolerance.FormatLimitDeviation3(0.0) == "0", "FormatLimitDeviation3 0");

            // 细牙与大规格螺纹底孔
            Check(Math.Abs(DrawingText.TapDrill("M10x1", 8.92) - 9.0) < 1e-6, "M10x1 tap drill = 9.0");
            Check(Math.Abs(DrawingText.TapDrill("M12×1.25", 10.65) - 10.75) < 1e-6, "M12×1.25 tap drill = 10.75");
            Check(Math.Abs(DrawingText.TapDrill("M18", 15.29) - 15.5) < 1e-6, "M18 coarse tap drill = 15.5");
        }

        static void TestTappedHoleAndSheetMetalAudits(){
            // 盲螺纹孔：0 退刀余量 + 铝件有效深 <1.8d + 剩壁过薄
            var hZeroRunout = new ModelHole {
                Axis = new V3(0, 0, 1), Radius = 0.0025, Lo = 0, Hi = 0.010, Depth = 0.010, Through = false, BlindHi = true,
                Spec = new HoleSpec { Kind = HoleKind.Tapped, ThreadSize = "M6", Depth = 10.0, ThreadFull = true, ThreadDepth = 10.0 }
            };
            var hAluShallow = new ModelHole {
                Axis = new V3(0, 0, 1), Radius = 0.0034, Lo = 0, Hi = 0.014, Depth = 0.014, Through = false, BlindHi = true,
                Spec = new HoleSpec { Kind = HoleKind.Tapped, ThreadSize = "M8", Depth = 14.0, ThreadFull = false, ThreadDepth = 10.0 }
            };
            var notesAlu = DrawingStandardsRules.AuditTappedHoles(new List<ModelHole> { hZeroRunout, hAluShallow }, DrawingMaterialFamily.Aluminum, new[] { 0.1, 0.1, 0.015 });
            Check(notesAlu.Any(n => n.Contains("M6") && n.Contains("退刀余量")), "flags 0 tap runout on M6 blind hole");
            Check(notesAlu.Any(n => n.Contains("M8") && n.Contains("1.8d")), "flags shallow M8 blind thread on aluminum");
            Check(notesAlu.Any(n => n.Contains("M8") && n.Contains("剩壁")), "flags 1mm thin remaining wall under 14mm blind hole in 15mm plate");

            // 非金属内螺纹提示镶牙套
            var notesPom = DrawingStandardsRules.AuditTappedHoles(new List<ModelHole> {
                new ModelHole { Axis = new V3(0, 0, 1), Radius = 0.0025, Lo = 0, Hi = 0.015, BlindHi = false,
                    Spec = new HoleSpec { Kind = HoleKind.Tapped, ThreadSize = "M6" } }
            }, DrawingMaterialFamily.NonMetal, new[] { 0.1, 0.1, 0.015 });
            Check(notesPom.Any(n => n.Contains("牙套")), "non-metal tapped hole suggests thread insert");

            // 厚板钣金 t=5mm 折弯内圆角 R1.5 (<0.8t=4mm) 触发刨槽折弯红线
            var heavySheet = new ModelFacts { SheetMetal = true, SheetThicknessMm = 5.0, Size = new[] { 0.2, 0.1, 0.05 } };
            heavySheet.BendInnerRadiiMm.Add(1.5);
            var sheetNotes = DrawingStandardsRules.AuditSheetMetal(heavySheet, DrawingProcessCategory.SheetMetalHeavy);
            Check(sheetNotes.Any(n => n.Contains("刨槽折弯")), "t=5mm with R1.5 flags V-grooving red line");

            var heavySheetOk = new ModelFacts { SheetMetal = true, SheetThicknessMm = 5.0, Size = new[] { 0.2, 0.1, 0.05 } };
            heavySheetOk.BendInnerRadiiMm.Add(5.0);
            Check(DrawingStandardsRules.AuditSheetMetal(heavySheetOk, DrawingProcessCategory.SheetMetalHeavy).Count == 0, "t=5mm with R5.0 passes");
        }

        static void TestMaterialAndSurfaceRedLines(){
            var n1 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.ToolSteel,
                new DrawingMeta { Material = "Cr12MoV", SurfaceTreatment = "化学镍", HeatTreatment = "HRC58-62" }, false, 120);
            Check(n1.Any(x => x.Contains("Cr12MoV")), "Cr12MoV + Ni plating flagged");

            var n2 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.SpringSteel,
                new DrawingMeta { Material = "65Mn", HeatTreatment = "整体淬火 HRC58-62" }, false, 120);
            Check(n2.Any(x => x.Contains("65Mn") && x.Contains("HRC42-48")), "65Mn + HRC58 flagged");

            var n3 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.Weldment, DrawingMaterialFamily.FreeCutStainless,
                new DrawingMeta { Material = "SUS303" }, false, 400);
            Check(n3.Any(x => x.Contains("SUS303") && x.Contains("SUS304")), "SUS303 weldment flagged");

            var n4 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { Material = "Q235-B", HeatTreatment = "表面淬火" }, false, 150);
            Check(n4.Any(x => x.Contains("Q235")), "Q235 + quench flagged");

            var n5 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { Material = "45#", SurfaceTreatment = "黑色电泳" }, true, 150);
            Check(n5.Any(x => x.Contains("电泳")), "electrophoresis + precision fit flagged");

            var n6 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.AluminumProfileSingle, DrawingMaterialFamily.AluminumProfile,
                new DrawingMeta { Material = "6063-T5", SurfaceTreatment = "本色氧化" }, false, 6400);
            Check(n6.Any(x => x.Contains("6m")), "6400mm profile > 6m flagged");
            Check(n6.Any(x => x.Contains("填「无」")), "profile surface oxidation flagged");

            var n7 = DrawingStandardsRules.AuditMaterialAndSurface(DrawingProcessCategory.MachinedLargePlate, DrawingMaterialFamily.Aluminum,
                new DrawingMeta { Material = "5083", SurfaceTreatment = "本色氧化" }, false, 800);
            Check(n7.Any(x => x.Contains("去应力")), "5083 large plate suggests stress-relieved stock");
            Check(n7.Any(x => x.Contains("本色光亮氧化")), "aluminum 本色氧化 suggests 本色光亮氧化");
        }

        static void TestRevisionTechReqsAndDeliveryGate(){
            // 版本替换 vs 返修追加工 vs 普通流水号
            var rVer = DrawingStandardsRules.DetectRevision("SK26.01-02-003-A");
            Check(rVer.Kind == DrawingRevisionKind.VersionReplace && rVer.Tag == "-A", "-A -> VersionReplace");
            var rRew = DrawingStandardsRules.DetectRevision("SK26.01-02-003-G1");
            Check(rRew.Kind == DrawingRevisionKind.Rework && rRew.Tag == "-G1", "-G1 -> Rework");
            var rNorm = DrawingStandardsRules.DetectRevision("SK26.01-OK310-02-01A");
            Check(rNorm.Kind == DrawingRevisionKind.None, "normal serial 01A must not false-trigger revision");

            // 技术要求按大类净化
            var trThin = DrawingStandardsRules.BuildTechRequirements(DrawingProcessCategory.SheetMetalThin, DrawingMaterialFamily.StainlessSteel,
                new DrawingMeta { Material = "SUS304" }, "A3", 1.5, false, false, null);
            Check(!trThin.Any(l => l.Contains("未注倒角 C1") || l.Contains("气保焊")), "thin sheet tech req has no C1 or welding text");
            Check(trThin.Any(l => l.Contains("GB/T 1804-2000-c")), "thin sheet uses GB/T 1804-2000-c");

            var trWeld = DrawingStandardsRules.BuildTechRequirements(DrawingProcessCategory.Weldment, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { Material = "Q235", SurfaceTreatment = "喷塑" }, "A3", 5.0, true, true, null);
            Check(trWeld.Any(l => l.Contains("气保焊") && l.Contains("焊高对照表")), "weldment tech req includes MAG 135 & weld table");
            Check(trWeld.Any(l => l.Contains("焊后消除残余应力") && l.Contains("精加工")), "weldment with datum includes post-weld machining sequence");
            Check(trWeld.Any(l => l.Contains("遮蔽")), "painted weldment includes masking clause");

            var trRew = DrawingStandardsRules.BuildTechRequirements(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { Material = "45#" }, "A4", 12.0, false, false, rRew);
            Check(trRew.Any(l => l.Contains("原件追加工") && l.Contains("-G1")), "rework tech req includes 原件追加工 clause");

            // 交付第一层门禁
            var gate = DrawingStandardsRules.AuditSheetTexts(new[] {
                "刻字：错误: 没有参考",
                @"C:\Users\admin\Desktop\test.par",
                "1. 气保焊（MAG 135）",
                "2. 未注倒角 C1"
            }, DrawingProcessCategory.SheetMetalThin, DrawingMaterialFamily.StainlessSteel);
            Check(gate.Any(g => g.Contains("错误: 没有参考")), "gate catches broken ref");
            Check(gate.Any(g => g.Contains("绝对路径")), "gate catches local path leak");
            Check(gate.Any(g => g.Contains("焊接技术要求")), "gate catches stale weld note on sheet metal");
            Check(gate.Any(g => g.Contains("未注倒角 C1")), "gate catches stale C1 on thin sheet metal");
        }

        static void TestWave5FrameOpenSlotAndObtuseRules(){
            const double mm = 0.001;

            // 1. .asm 智能分流：铝型材架(017/018) vs 方管焊接架(009) vs 真正 BOM 总装图
            var af018 = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-018",
                PartName = "线槽架子",
                Category8 = "8类型材",
                SurfaceTreatment = "无",
                StructuralFrameCount = 3,
                TotalLeafCount = 27,
                AluProfileLeafCount = 23,
                DistinctOtherProjectPartCount = 0
            };
            af018.AluSectionTokens.AddRange(new[] { "40*40", "40*40", "40*40" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(af018) == AssemblyDrawingRole.AluminumProfileFrame, "018.asm -> AluminumProfileFrame");
            Check(DrawingStandardsRules.InferFrameMaterialSpecNote(af018, DrawingProcessCategory.AluminumProfileFrame) == "使用40*40铝型材", "018 spec note 使用40*40铝型材");
            Check(!DrawingStandardsRules.ShouldHideInProfileFrameView(@"C:\Program Files\NDS\TianGong 2025\Frames\Frames\铝型材\40x40常规(简化).par", "40x40常规(简化).par:1"), "keep 40x40 profile visible");
            Check(DrawingStandardsRules.ShouldHideInProfileFrameView(@"D:\桌面\SKSD-SP14-001.par", "SKSD-SP14-001.par:1"), "hide SKSD-SP14-001 foot bracket in profile frame");
            Check(!DrawingStandardsRules.IsDistinctProjectManufacturedChild("SKSD-SP14-001", "SK26.01-SD-15-018"), "SKSD standard hardware not counted as distinct project child");

            var af009 = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-009",
                PartName = "缓存按钮盒支架",
                SurfaceTreatment = "哑光喷塑RAL9003",
                TotalLeafCount = 11,
                SteelTubeLeafCount = 4,
                DistinctOtherProjectPartCount = 0
            };
            af009.SteelSectionTokens.AddRange(new[] { "40*40*3", "40*40*3" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(af009) == AssemblyDrawingRole.WeldmentFrame, "009.asm -> WeldmentFrame");
            Check(DrawingStandardsRules.InferFrameMaterialSpecNote(af009, DrawingProcessCategory.Weldment) == "使用40*40*3方管焊接", "009 spec note 使用40*40*3方管焊接");

            var afTrueAsm = new AssemblyFrameFacts {
                FileStem = "总装配",
                PartName = "总装配",
                TotalLeafCount = 12,
                AluProfileLeafCount = 4,
                DistinctOtherProjectPartCount = 4
            };
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afTrueAsm) == AssemblyDrawingRole.BomAssembly, "true assembly with >=2 project children stays BomAssembly");

            // 2. 型材框架 ≤16 个落点时仍必须清理 T 槽线与双壁线（0 / 980 / 1980 / 3980）并剔除端面挤压腔孔
            var f018 = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 3980 * mm, 0), DwgEdge.Line(3980 * mm, 0, 3980 * mm, 2500 * mm),
                DwgEdge.Line(3980 * mm, 2500 * mm, 0, 2500 * mm), DwgEdge.Line(0, 2500 * mm, 0, 0),
                // 左端柱内壁 + T 槽线
                DwgEdge.Line(16 * mm, 0, 16 * mm, 2500 * mm), DwgEdge.Line(24 * mm, 0, 24 * mm, 2500 * mm), DwgEdge.Line(40 * mm, 0, 40 * mm, 2500 * mm),
                // 中间立柱 1 (980..1020) 与立柱 2 (1980..2020)
                DwgEdge.Line(980 * mm, 0, 980 * mm, 2500 * mm), DwgEdge.Line(1000 * mm, 0, 1000 * mm, 2500 * mm), DwgEdge.Line(1020 * mm, 0, 1020 * mm, 2500 * mm),
                DwgEdge.Line(1980 * mm, 0, 1980 * mm, 2500 * mm), DwgEdge.Line(2020 * mm, 0, 2020 * mm, 2500 * mm),
                // 右端柱内壁 3940
                DwgEdge.Line(3940 * mm, 0, 3940 * mm, 2500 * mm),
                // 端面 40×40 方框中心的挤压空腔孔 (20, 20) 应被剔除，侧壁真实加工孔 (500, 20) 应保留
                DwgEdge.Line(0, 40 * mm, 3980 * mm, 40 * mm),
                DwgEdge.Circle(20 * mm, 20 * mm, 3.4 * mm),
                DwgEdge.Circle(500 * mm, 20 * mm, 4.5 * mm)
            };
            var filt018 = DrawingProfileRules.FilterProfileFrameEdges(f018);
            Check(!filt018.Any(e => e.Kind == DwgKind.Circle && Math.Abs(e.Cx - 20 * mm) < 1e-5), "end-face extrusion center bore filtered out");
            Check(filt018.Any(e => e.Kind == DwgKind.Circle && Math.Abs(e.Cx - 500 * mm) < 1e-5), "real side-drilled hole on bar kept");
            var run018 = DrawingPlan.Ordinate(filt018, true, 0.05, DrawingPlan.Box(filt018), false, 0.008, 0, null, false, 0.0, true, 0.040);
            var coords018 = new[] { run018.Origin }.Concat(run018.Targets).Select(t => Math.Round(t.Coord * 1000.0, 1)).OrderBy(x => x).ToArray();
            Check(coords018.SequenceEqual(new[] { 0.0, 500.0, 980.0, 1980.0, 3980.0 }),
                "profile frame <=16 targets simplified cleanly to 0/500/980/1980/3980 (got " + string.Join(",", coords018) + ")");

            // 3. 开口 U 型槽识别（仿 014.par 两个斜向 32 槽 + 一个斜向 23 槽，以及外凸圆头销子防误判）
            var shim = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 100 * mm, 0),
                DwgEdge.Line(0, 0, 0, 305.06 * mm),
                DwgEdge.Line(305.06 * mm, 0, 305.06 * mm, 7.07 * mm),
                DwgEdge.Line(100 * mm, 0, 305.06 * mm, 7.07 * mm)
            };
            // 构造顶边开口的垂直 U 槽（宽 32 = 2×R16，深 40）与另一个同宽 U 槽 + 一个宽 23 槽
            var plateU = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 260 * mm, 0),
                DwgEdge.Line(0, 0, 0, 150 * mm),
                DwgEdge.Line(260 * mm, 0, 260 * mm, 150 * mm),
                DwgEdge.Line(0, 150 * mm, 44 * mm, 150 * mm),
                DwgEdge.Line(76 * mm, 150 * mm, 118.5 * mm, 150 * mm),
                DwgEdge.Line(141.5 * mm, 150 * mm, 184 * mm, 150 * mm),
                DwgEdge.Line(216 * mm, 150 * mm, 260 * mm, 150 * mm),
                // U 槽 1：中心 (60, 110)，R16，下半圆 (-π 从左 44,110 经底 60,94 到右 76,110)
                DwgEdge.Line(44 * mm, 150 * mm, 44 * mm, 110 * mm),
                DwgEdge.Line(76 * mm, 150 * mm, 76 * mm, 110 * mm),
                DwgEdge.Arc(60 * mm, 110 * mm, 16 * mm, Math.PI, 44 * mm, 110 * mm, 76 * mm, 110 * mm),
                // U 槽 2：中心 (200, 110)，R16
                DwgEdge.Line(184 * mm, 150 * mm, 184 * mm, 110 * mm),
                DwgEdge.Line(216 * mm, 150 * mm, 216 * mm, 110 * mm),
                DwgEdge.Arc(200 * mm, 110 * mm, 16 * mm, Math.PI, 184 * mm, 110 * mm, 216 * mm, 110 * mm),
                // U 槽 3：中心 (130, 110)，R11.5 (宽 23)
                DwgEdge.Line(118.5 * mm, 150 * mm, 118.5 * mm, 110 * mm),
                DwgEdge.Line(141.5 * mm, 150 * mm, 141.5 * mm, 110 * mm),
                DwgEdge.Arc(130 * mm, 110 * mm, 11.5 * mm, Math.PI, 118.5 * mm, 110 * mm, 141.5 * mm, 110 * mm)
            };
            var openGroups = DrawingFeatureRules.FindOpenSlots(plateU, null);
            Check(openGroups.Count == 2
                && openGroups.Any(g => Math.Abs(g.WidthMm - 32.0) < 0.05 && g.Count == 2)
                && openGroups.Any(g => Math.Abs(g.WidthMm - 23.0) < 0.05 && g.Count == 1),
                "FindOpenSlots detects 2-32 and 23 open U-slots");

            var exclArcs = new HashSet<DwgEdge>(openGroups.SelectMany(g => g.Slots.Select(s => s.Arc)));
            Check(DrawingPlan.Radii(plateU, exclArcs).Count == 0, "open U-slot bottom arcs excluded from Radii");

            // 外凸圆头销子绝不能误判为开口 U 型槽
            var convexPin = new List<DwgEdge> {
                DwgEdge.Line(-6 * mm, 0, -6 * mm, 20 * mm),
                DwgEdge.Line(6 * mm, 0, 6 * mm, 20 * mm),
                DwgEdge.Line(-6 * mm, 20 * mm, 6 * mm, 20 * mm),
                DwgEdge.Arc(0, 0, 6 * mm, -Math.PI, 6 * mm, 0, -6 * mm, 0)
            };
            Check(DrawingFeatureRules.FindOpenSlots(convexPin, null).Count == 0, "convex rounded-head pin never mistaken for open U-slot");

            // 4. 斜面折点与尖角极值落点（014 的 100 / 305.06，016 V 型块的 10 / 45 / 55 / 90）+ 4-C10 外角倒角
            var poly014 = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 0, 305.06 * mm),
                DwgEdge.Line(0, 0, 100 * mm, 0),
                DwgEdge.Line(100 * mm, 0, 305.06 * mm, 205.06 * mm),
                DwgEdge.Line(0, 305.06 * mm, 305.06 * mm, 205.06 * mm)
            };
            var tx014 = DrawingPlan.Targets(poly014, true).Select(t => Math.Round(t.Coord * 1000.0, 2)).OrderBy(x => x).ToArray();
            Check(tx014.SequenceEqual(new[] { 0.0, 100.0, 305.06 }), "polygon corner & tip targets 0 / 100 / 305.06 (got " + string.Join(",", tx014) + ")");

            var vBlock = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 100 * mm, 0),
                DwgEdge.Line(0, 0, 0, 60 * mm),
                DwgEdge.Line(100 * mm, 0, 100 * mm, 60 * mm),
                DwgEdge.Line(0, 60 * mm, 10 * mm, 60 * mm),
                DwgEdge.Line(10 * mm, 60 * mm, 45 * mm, 25 * mm),
                DwgEdge.Line(45 * mm, 25 * mm, 55 * mm, 25 * mm),
                DwgEdge.Line(55 * mm, 25 * mm, 90 * mm, 60 * mm),
                DwgEdge.Line(90 * mm, 60 * mm, 100 * mm, 60 * mm)
            };
            var txV = DrawingPlan.Targets(vBlock, true).Select(t => Math.Round(t.Coord * 1000.0, 1)).OrderBy(x => x).ToArray();
            Check(txV.SequenceEqual(new[] { 0.0, 10.0, 45.0, 55.0, 90.0, 100.0 }), "V-block transition vertices 0/10/45/55/90/100");
            Check(DrawingPlan.Chamfers(vBlock).Count == 0, "V-block 35mm groove walls not mistaken for chamfers");

            var c10Plate = new List<DwgEdge> {
                DwgEdge.Line(10 * mm, 0, 210 * mm, 0), DwgEdge.Line(220 * mm, 10 * mm, 220 * mm, 140 * mm),
                DwgEdge.Line(210 * mm, 150 * mm, 10 * mm, 150 * mm), DwgEdge.Line(0, 140 * mm, 0, 10 * mm),
                DwgEdge.Line(0, 10 * mm, 10 * mm, 0), DwgEdge.Line(210 * mm, 0, 220 * mm, 10 * mm),
                DwgEdge.Line(220 * mm, 140 * mm, 210 * mm, 150 * mm), DwgEdge.Line(10 * mm, 150 * mm, 0, 140 * mm)
            };
            var c10Groups = DrawingPlan.Chamfers(c10Plate);
            Check(c10Groups.Count == 1 && c10Groups[0].Count == 4 && Math.Abs(c10Groups[0].RadiusMm - 10.0) < 1e-6, "220x150 plate detects 4-C10");
            Check(DrawingFeatureRules.FindAngles(c10Plate).Count == 0, "4-C10 corners not double-dimensioned as 45 deg angles");

            // 5. 等厚平板侧视投影去重（过滤斜面投影碎线，仅保留板厚）
            var flatEdge = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 305.06 * mm, 0),
                DwgEdge.Line(0, 2 * mm, 305.06 * mm, 2 * mm),
                DwgEdge.Line(0, 0, 0, 2 * mm),
                DwgEdge.Line(63.5 * mm, 0, 63.5 * mm, 2 * mm),
                DwgEdge.Line(140.8 * mm, 0, 140.8 * mm, 2 * mm),
                DwgEdge.Line(305.06 * mm, 0, 305.06 * mm, 2 * mm)
            };
            Check(DrawingPlan.IsUniformThicknessEdgeView(flatEdge, true), "2mm shim edge view recognized as uniform thickness");
            var steppedEdge = new List<DwgEdge>(flatEdge) { DwgEdge.Line(50 * mm, 1 * mm, 120 * mm, 1 * mm) };
            Check(!DrawingPlan.IsUniformThicknessEdgeView(steppedEdge, true), "stepped edge view not suppressed");

            // 6. 刻字 / Note 气泡钝角几何准则 + 缺失「零件名称」标题栏预检
            double cosObtuseW, cosAcuteE, cosObtuseE, cosVert;
            Check(DrawingStandardsRules.ChooseObtuseTextWestSide(0.240, 0.220), "elbow left of arrow -> choose West");
            Check(DrawingStandardsRules.IsBalloonAngleObtuse(0.240, 0.100, 0.220, 0.080, true, out cosObtuseW) && cosObtuseW < -0.5, "down-left leader + West text = 135 deg obtuse");
            Check(!DrawingStandardsRules.IsBalloonAngleObtuse(0.240, 0.100, 0.220, 0.080, false, out cosAcuteE) && cosAcuteE > 0.5, "down-left leader + East text = 45 deg acute REJECTED");
            Check(DrawingStandardsRules.IsBalloonAngleObtuse(0.240, 0.100, 0.260, 0.080, false, out cosObtuseE) && cosObtuseE < -0.5, "down-right leader + East text = 135 deg obtuse");
            Check(!DrawingStandardsRules.IsBalloonAngleObtuse(0.240, 0.100, 0.239, 0.070, true, out cosVert), "near-vertical ~92 deg leader rejected as not clearly obtuse");

            var missingNameNotes = DrawingStandardsRules.AuditMaterialAndSurface(
                DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { FileStem = "SKSD-SP14-001", PartName = "", Material = "Q235" }, false, 110);
            Check(missingNameNotes.Any(n => n.Contains("零件名称")), "missing PartName flagged when FileStem present");

            // 7. DwgSpace 主视图区与轴测区接缝 (Main[2]=204mm..Iso[0]=212mm) 连续画布测试，防止刻字/引线跨接缝被误判越界叠压焊高表
            var a4Space = new DwgSpace(SheetZones.A4());
            a4Space.AddView(new[] { 0.220, 0.074, 0.279, 0.160 });
            a4Space.Add(0.150, 0.045, 0.201, 0.076); // 模拟焊高对照表占位
            var weldOverlapShelf = new[] { 0.158, 0.068, 0.206, 0.075 };
            var cleanCrossSeamShelf = new[] { 0.168, 0.093, 0.219, 0.100 };
            Check(!a4Space.Free(weldOverlapShelf), "shelf overlapping weld table rejected by Free()");
            Check(a4Space.InsideAndClearOfViews(cleanCrossSeamShelf) && a4Space.Free(cleanCrossSeamShelf),
                "obtuse engrave shelf spanning across Main/Iso seam (168..219mm, y=93..100mm) allowed");
        }

        static void TestWave6ReviewFixesAndEdgeCases(){
            const double mm = 0.001;

            // 1. 焊件端板 vs 方管规格消歧（防止「顶板_150x150x10.par」按 ASCII 排序压过「60x60x4方管」输出错误规格）
            Check(!DrawingStandardsRules.IsSteelSectionMemberName(@"D:\models\顶板_150x150x10.par", "顶板_150x150x10.par:1"), "150x150x10 top plate must not be classified as square tube");
            Check(!DrawingStandardsRules.IsSteelSectionMemberName(@"D:\models\底板_300x150x10.par", "底板_300x150x10.par:1"), "300x150x10 base plate must not be classified as square tube");
            Check(!DrawingStandardsRules.IsSteelSectionMemberName(@"D:\models\100x100x12.par", ""), "thick solid/plate 100x100x12 must not be classified as hollow tube");
            Check(DrawingStandardsRules.IsSteelSectionMemberName(@"D:\models\60x60x4方管_L900.par", ""), "60x60x4 square tube recognized");

            // 2. 焊件同图号拆分下料子件（SK26.01-SD-15-025-1 / -02）不误判为外部独立图号件
            Check(!DrawingStandardsRules.IsDistinctProjectManufacturedChild("SK26.01-SD-15-025-1", "SK26.01-SD-15-025"), "sub-plate -1 belongs to same weldment");
            Check(!DrawingStandardsRules.IsDistinctProjectManufacturedChild("SK26.01-SD-15-025-02", "SK26.01-SD-15-025"), "sub-plate -02 belongs to same weldment");
            Check(DrawingStandardsRules.IsDistinctProjectManufacturedChild("SK26.01-SD-15-026", "SK26.01-SD-15-025"), "different part number -026 is distinct project part");

            // 3. 小型喷塑焊接支架 (<400mm) 不盲加平面度 0.15，中大型焊件保留 0.15/0.2
            Check(DrawingStandardsRules.LargeFaceFlatnessTolMm(DrawingProcessCategory.Weldment, 160) == "", "160mm small welded bracket skips auto flatness");
            Check(DrawingStandardsRules.LargeFaceFlatnessTolMm(DrawingProcessCategory.Weldment, 920) == "0.15", "920mm welded column gets 0.15 flatness");

            // 4. 被圆柱接缝拆成两段 90° 共圆弧的 U 型开口槽 + 平底矩形开口槽（含正交与 45° 斜边）+ 外凸方舌防误判
            var splitAndFlatPlate = new List<DwgEdge> {
                // 外框 200×120（右侧带一处 20×15 外凸方舌：x=200..215, y=45..65，绝不能误判为开口槽）
                DwgEdge.Line(0, 0, 100 * mm, 0),
                DwgEdge.Line(120 * mm, 0, 200 * mm, 0),
                DwgEdge.Line(200 * mm, 0, 200 * mm, 45 * mm),
                DwgEdge.Line(200 * mm, 45 * mm, 215 * mm, 45 * mm),
                DwgEdge.Line(215 * mm, 45 * mm, 215 * mm, 65 * mm),
                DwgEdge.Line(215 * mm, 65 * mm, 200 * mm, 65 * mm),
                DwgEdge.Line(200 * mm, 65 * mm, 200 * mm, 120 * mm),
                DwgEdge.Line(200 * mm, 120 * mm, 0, 120 * mm),
                DwgEdge.Line(0, 120 * mm, 0, 79 * mm),
                DwgEdge.Line(0, 61 * mm, 0, 0),
                // (a) 左边 (-X 开口) 被拆为上下两段 90° 弧的 U 型槽：圆心 (30, 70)，R=9 (宽 18)
                DwgEdge.Line(0, 79 * mm, 30 * mm, 79 * mm),
                DwgEdge.Line(0, 61 * mm, 30 * mm, 61 * mm),
                DwgEdge.Arc(30 * mm, 70 * mm, 9 * mm, -Math.PI * 0.5, 30 * mm, 79 * mm, 39 * mm, 70 * mm),
                DwgEdge.Arc(30 * mm, 70 * mm, 9 * mm, -Math.PI * 0.5, 39 * mm, 70 * mm, 30 * mm, 61 * mm),
                // (b) 底边 (-Y 开口) 平底矩形开口槽：x=100..120 (宽 20)，深 28
                DwgEdge.Line(100 * mm, 0, 100 * mm, 28 * mm),
                DwgEdge.Line(120 * mm, 0, 120 * mm, 28 * mm),
                DwgEdge.Line(100 * mm, 28 * mm, 120 * mm, 28 * mm)
            };
            var slotsFound = DrawingFeatureRules.FindOpenSlots(splitAndFlatPlate, null);
            Check(slotsFound.Count == 2
                && slotsFound.Any(g => Math.Abs(g.WidthMm - 18.0) < 0.05 && !g.Leader.IsFlatBottom && g.Leader.Arc2 != null)
                && slotsFound.Any(g => Math.Abs(g.WidthMm - 20.0) < 0.05 && g.Leader.IsFlatBottom),
                "FindOpenSlots detects split-semicircle U-slot (18) and flat-bottom open slot (20) while rejecting protruding tongue (got " + slotsFound.Count + ")");
            var splitTargets = DrawingPlan.Targets(splitAndFlatPlate, true).Select(t => Math.Round(t.Coord * 1000.0, 1)).ToList();
            Check(splitTargets.Contains(30.0), "Targets extracts center X=30 of split-semicircle U-slot");

            // 5. 连续立柱上的 T 型搭接斜撑/角筋板折点 + 10mm 焊件端板保留 + 副视图坐标链尾端闭合
            var weldPost = new List<DwgEdge> {
                // 底板 z=0..10 (高 300)，方管 z=10..910 (高 60)，顶板 z=910..920 (高 150)，三角筋板 z=10..90 搭接在连续方管外壁上
                DwgEdge.Line(0, -150 * mm, 0, 150 * mm),
                DwgEdge.Line(10 * mm, -150 * mm, 10 * mm, 150 * mm),
                DwgEdge.Line(0, -150 * mm, 10 * mm, -150 * mm),
                DwgEdge.Line(0, 150 * mm, 10 * mm, 150 * mm),
                DwgEdge.Line(10 * mm, -30 * mm, 910 * mm, -30 * mm),
                DwgEdge.Line(10 * mm, 30 * mm, 910 * mm, 30 * mm),
                DwgEdge.Line(10 * mm, 30 * mm, 90 * mm, 30 * mm),
                DwgEdge.Line(10 * mm, 75 * mm, 90 * mm, 30 * mm), // 筋板斜边 T 型搭接在 z=90 方管外壁
                DwgEdge.Line(910 * mm, -75 * mm, 910 * mm, 75 * mm),
                DwgEdge.Line(920 * mm, -75 * mm, 920 * mm, 75 * mm),
                DwgEdge.Line(910 * mm, -75 * mm, 920 * mm, -75 * mm),
                DwgEdge.Line(910 * mm, 75 * mm, 920 * mm, 75 * mm)
            };
            var runPost = DrawingPlan.Ordinate(weldPost, true, 0.125, DrawingPlan.Box(weldPost), false, 0.008, 0, null, false, 0.0, true, 0.0);
            var postCoords = new[] { runPost.Origin }.Concat(runPost.Targets).Select(t => Math.Round(t.Coord * 1000.0, 1)).OrderBy(x => x).ToArray();
            Check(postCoords.SequenceEqual(new[] { 0.0, 10.0, 90.0, 910.0, 920.0 }),
                "welded post keeps 10mm endplates and T-junction gusset 0/10/90/910/920 (got " + string.Join(",", postCoords) + ")");

            // 副视图去重后若仍有中间新特征（如 980/1980），必须保留最远端外框 3980 使坐标链闭合
            var subRun = DrawingPlan.Ordinate(new List<DwgEdge> {
                DwgEdge.Line(0, 0, 0, 440 * mm),
                DwgEdge.Line(980 * mm, 0, 980 * mm, 440 * mm),
                DwgEdge.Line(1980 * mm, 0, 1980 * mm, 440 * mm),
                DwgEdge.Line(3980 * mm, 0, 3980 * mm, 440 * mm),
                DwgEdge.Line(0, 0, 3980 * mm, 0),
                DwgEdge.Line(0, 440 * mm, 3980 * mm, 440 * mm)
            }, true, 0.05, new[] { 0.0, 0.0, 3.980, 0.440 }, true, 0.008, 0, null, false, 0.0, false, 0.0);
            var filteredSub = DrawingPlan.FilterNewTargets(subRun,
                t => Math.Abs(t.Coord) < 1e-4 || Math.Abs(t.Coord - 3.980) < 1e-4, 0.05, 0.0);
            var subCoords = new[] { filteredSub.Origin }.Concat(filteredSub.Targets).Select(t => Math.Round(t.Coord * 1000.0, 1)).OrderBy(x => x).ToArray();
            Check(subCoords.SequenceEqual(new[] { 0.0, 980.0, 1980.0, 3980.0 }),
                "FilterNewTargets keeps far outer bound 3980 on multi-target secondary chain (got " + string.Join(",", subCoords) + ")");

            // 6. 平直 180° 无折角水平共线引线不算合格钝角折线；批量过滤不误杀中文垫片与型材架
            double cosFlat;
            Check(!DrawingStandardsRules.IsBalloonAngleObtuse(0.240, 0.100, 0.215, 0.100, true, out cosFlat), "flat 180 deg collinear leader rejected");
            string reason;
            Check(DrawingBatch.Custom(@"D:\work\角垫片.par", "", out reason), "custom 角垫片.par selected in batch");
            Check(DrawingBatch.Custom(@"D:\work\型材支架.asm", "", out reason), "custom 型材支架.asm selected in batch");
            Check(!DrawingBatch.Custom(@"D:\work\弹簧垫片M8.par", "", out reason), "standard 弹簧垫片M8.par skipped in batch");
            Check(!DrawingBatch.Custom(@"D:\work\铝型材40x40.par", "", out reason), "raw 铝型材40x40.par stock skipped in batch");
        }

        static void TestWave7Round2FixesAndEdgeCases(){
            const double mm = 0.001;

            // 1. .asm 标题栏「材料」动态公式重绑（支持 R1 / R / G 及内嵌前缀，对已重绑 /CP 保持幂等）
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{材料|R1}") == "%{材料/CP|R1}", "rebind %{材料|R1}");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{材料|R}") == "%{材料/CP|R}", "rebind %{材料|R}");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{材料|G}") == "%{材料/CP|G}", "rebind %{材料|G}");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("材料：%{材料|R1}") == "材料：%{材料/CP|R1}", "rebind embedded %{材料|R1}");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{材料/CP|R1}") == null, "already rebound %{材料/CP|R1} is idempotent");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{零件名称|R1}") == null, "unrelated formula untouched");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("") == null && DrawingStandardsRules.RebindAssemblyMaterialFormula(null) == null, "empty/null formula safe");

            // 2. ClassifyAssemblyRole：带 ≥2 个项目编码附件的铝型材框架 vs 含少量型材杆的真实子装配 vs 无方管多板拼焊件
            var afFrameWithAcc = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-017",
                PartName = "安全防护支架",
                TotalLeafCount = 14,
                AluProfileLeafCount = 6,
                DistinctOtherProjectPartCount = 3,
                DistinctOtherProjectSubAsmCount = 0
            };
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afFrameWithAcc) == AssemblyDrawingRole.AluminumProfileFrame,
                "profile frame with >=2 project-coded accessories stays AluminumProfileFrame");

            var afStructFrameAcc = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-030",
                PartName = "上料护罩组件",
                StructuralFrameCount = 1,
                TotalLeafCount = 12,
                AluProfileLeafCount = 4,
                DistinctOtherProjectPartCount = 5
            };
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afStructFrameAcc) == AssemblyDrawingRole.AluminumProfileFrame,
                "StructuralFrame with 5 project-coded panels stays AluminumProfileFrame");

            var afRealSubAsm = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-02A",
                PartName = "相机检测工装",
                StructuralFrameCount = 0,
                TotalLeafCount = 14,
                AluProfileLeafCount = 2,
                DistinctOtherProjectPartCount = 8,
                DistinctOtherProjectSubAsmCount = 0
            };
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afRealSubAsm) == AssemblyDrawingRole.BomAssembly,
                "flat fixture assembly with 2 profile posts and 8 machined project parts stays BomAssembly");

            var afMultiPlateWeld = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-025",
                PartName = "重型支座",
                TotalLeafCount = 4,
                SteelTubeLeafCount = 0,
                WeldPlateOrBlockLeafCount = 3,
                InternalSubPieceLeafCount = 4,
                DistinctOtherProjectPartCount = 0,
                DistinctOtherProjectSubAsmCount = 0
            };
            afMultiPlateWeld.ChildMaterials.AddRange(new[] { "Q235", "Q235", "Q235B" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afMultiPlateWeld) == AssemblyDrawingRole.WeldmentFrame,
                "multi-plate weldment without tubes classified as WeldmentFrame");
            Check(DrawingStandardsRules.InferWeldmentMaterial(afMultiPlateWeld) == "Q235-B",
                "InferWeldmentMaterial normalizes child Q235 to Q235-B");

            var afTop00 = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-00",
                PartName = "工位设备",
                TotalLeafCount = 4,
                DistinctOtherProjectPartCount = 0
            };
            afTop00.ChildMaterials.Add("Q235");
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afTop00) == AssemblyDrawingRole.BomAssembly,
                "-00 top assembly stem always stays BomAssembly");

            // 3. 批量出图队列上下文：自动取消勾选框架内部子装 / 焊件拆分下料子件，保留 -00 总装下属 -01 零件及无装配上下文独立板件
            string why;
            Check(!DrawingBatch.Custom(@"D:\work\框架_1.asm", "", out why), "internal 框架_1.asm skipped");
            Check(!DrawingBatch.Custom(@"D:\work\Frames\铝型材\40x40_1.par", "", out why), "Frames\\ member skipped");
            Check(!DrawingBatch.Custom(@"D:\work\角撑板_2.par", "", out why), "auto gusset 角撑板_2.par skipped");
            Check(DrawingBatch.Custom(@"D:\standalone_nonexistent_dir\底板_1.par", "", out why),
                "standalone 底板_1.par without assembly context kept");
            Check(!DrawingBatch.Custom(@"D:\standalone_nonexistent_dir\底板_1.par", "", out why, new[] { "焊架01" }),
                "底板_1.par with assembly context skipped as internal weld member");

            var batchJobs = new List<DrawingJob> {
                new DrawingJob { File = @"D:\proj\SK26.01-SD-15-00.asm", Selected = true },
                new DrawingJob { File = @"D:\proj\SK26.01-SD-15-01.par", Selected = true },
                new DrawingJob { File = @"D:\proj\SK26.01-SD-15-009.asm", Selected = true },
                new DrawingJob { File = @"D:\proj\SK26.01-SD-15-009-1.par", Selected = true },
                new DrawingJob { File = @"D:\proj\SK26.01-SD-15-009_02.par", Selected = true },
                new DrawingJob { File = @"D:\proj\SK26.01-SD-15-009-底板.par", Selected = true }
            };
            DrawingBatch.ApplyBatchContext(batchJobs, "", 1);
            Check(batchJobs[1].Selected, "-01 under -00 top assembly stays selected");
            Check(batchJobs[2].Selected, "weldment -009.asm stays selected");
            Check(!batchJobs[3].Selected && !batchJobs[4].Selected && !batchJobs[5].Selected,
                "weldment internal sub-pieces -009-1 / _02 / -底板 deselected automatically");

            // 4. 技术要求「刻字字体要求：宋体五号字。」与厚折弯钣金（t≥4mm）「禁止刨槽折弯」
            var trPart = DrawingStandardsRules.BuildTechRequirements(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { Material = "45#" }, "A4", 10.0, false, false, null, true);
            Check(trPart.Any(l => l.Contains("刻字字体要求：宋体五号字")), "part tech req includes 宋体五号字 engraving font clause");
            var trNoEng = DrawingStandardsRules.BuildTechRequirements(DrawingProcessCategory.MachinedSmall, DrawingMaterialFamily.CarbonSteel,
                new DrawingMeta { Material = "45#" }, "A4", 10.0, false, false, null, false);
            Check(!trNoEng.Any(l => l.Contains("刻字字体要求")), "hasEngraving=false omits engraving font clause");
            var trAsm = DrawingStandardsRules.BuildTechRequirements(DrawingProcessCategory.Assembly, DrawingMaterialFamily.Unknown,
                new DrawingMeta(), "A3", 0, false, false, null, true);
            Check(!trAsm.Any(l => l.Contains("刻字字体要求")), "Assembly tech req never includes engraving font clause");

            var heavyBent = new ModelFacts {
                SheetMetal = true, SheetThicknessMm = 4.0, ProcessCategory = DrawingProcessCategory.SheetMetalHeavy,
                Size = new[] { 0.180, 0.120, 0.045 }
            };
            Check(DrawingStandardsRules.ShouldPlaceNoVGrooveBendNote(heavyBent), "t=4mm bent sheet metal places 禁止刨槽折弯 note");
            var heavyFlat = new ModelFacts {
                SheetMetal = true, SheetThicknessMm = 5.0, ProcessCategory = DrawingProcessCategory.SheetMetalHeavy,
                Size = new[] { 0.200, 0.120, 0.005 }
            };
            Check(!DrawingStandardsRules.ShouldPlaceNoVGrooveBendNote(heavyFlat), "unbent flat 5mm plate skips 禁止刨槽折弯 note");
            var stdBent = new ModelFacts {
                SheetMetal = true, SheetThicknessMm = 3.0, ProcessCategory = DrawingProcessCategory.SheetMetalStandard,
                Size = new[] { 0.180, 0.120, 0.045 }
            };
            stdBent.BendInnerRadiiMm.Add(3.0);
            Check(!DrawingStandardsRules.ShouldPlaceNoVGrooveBendNote(stdBent), "t=3mm standard sheet metal skips 禁止刨槽折弯 note");

            // 5. 抑制已被 X 与 Y 坐标链完全约束的单斜边过约束角度尺寸（同时保留未约束单斜边角度与对称锥角/V槽夹角）
            var rightTri = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 80 * mm, 0),
                DwgEdge.Line(0, 0, 0, 60 * mm),
                DwgEdge.Line(80 * mm, 0, 0, 60 * mm)
            };
            var triBox = DrawingPlan.Box(rightTri);
            var triRunH = DrawingPlan.Ordinate(rightTri, true, 1.0, triBox, false, 0.008);
            var triRunV = DrawingPlan.Ordinate(rightTri, false, 1.0, triBox, true, 0.008);
            Check(DrawingFeatureRules.FindAngles(rightTri).Count == 1, "without ordinate chains, single slant angle 36.9 deg is found");
            Check(DrawingFeatureRules.FindAngles(rightTri, null, DrawingPlan.RunCoords(triRunH), DrawingPlan.RunCoords(triRunV)).Count == 0,
                "single slant angle suppressed when both endpoints are in both X and Y ordinate chains");

            // 若两条同角平行斜线中第一条已由 XY 坐标完全约束、第二条未入坐标链，则第二条必须仍能标出角度（不被 seenAngles 误吞）
            var parallelSlants = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 120 * mm, 0),
                DwgEdge.Line(0, 0, 0, 80 * mm),
                DwgEdge.Line(0, 80 * mm, 40 * mm, 80 * mm),
                DwgEdge.Line(40 * mm, 80 * mm, 80 * mm, 50 * mm), // 平行斜边 1：dx=+40, dy=-30，端点 (40,80)-(80,50) 已在坐标链
                DwgEdge.Line(80 * mm, 50 * mm, 80 * mm, 30 * mm),
                DwgEdge.Line(80 * mm, 30 * mm, 120 * mm, 0)       // 平行斜边 2：dx=+40, dy=-30，Y=30 未入 Y 链 → 仍须标 36.9°
            };
            var partialXs = new List<double> { 0.0, 40 * mm, 80 * mm, 120 * mm };
            var partialYs = new List<double> { 0.0, 50 * mm, 80 * mm }; // 故意缺 30mm
            var remAngs = DrawingFeatureRules.FindAngles(parallelSlants, null, partialXs, partialYs);
            Check(remAngs.Count == 1 && Math.Abs(remAngs[0].AngleDeg - 36.9) < 0.2,
                "unconstrained parallel slant still gets angle dimension when sibling was over-constrained");

            // 对称双斜线锥角（IsIncludedCone == true）即使端点在坐标链中也必须保留角度标注
            var symCone = new List<DwgEdge> {
                DwgEdge.Line(0, 10 * mm, 20 * mm, 0),
                DwgEdge.Line(0, -10 * mm, 20 * mm, 0),
                DwgEdge.Line(0, -10 * mm, 0, 10 * mm)
            };
            Check(DrawingFeatureRules.FindAngles(symCone, null, new[] { 0.0, 20 * mm }, new[] { -10 * mm, 0.0, 10 * mm }).Count == 1,
                "symmetric cone included angle preserved even when endpoints are in X/Y chains");

            // 6. PlanObtuseBalloonPlacement：forceWest==null 西侧 actualW 校准、近左边界自动东翻与近垂直折线拉钝
            bool goW;
            double elbowX, leftX, cosCheck;
            DrawingStandardsRules.PlanObtuseBalloonPlacement(
                0.240, 0.100, 0.228, 0.080, 0.026, 0.297, null, null, out goW, out elbowX, out leftX);
            Check(goW && Math.Abs((leftX + 0.026) - elbowX) < 1e-9 && elbowX < 0.240 - 0.008
                && DrawingStandardsRules.IsBalloonAngleObtuse(0.240, 0.100, elbowX, 0.080, goW, out cosCheck),
                "forceWest==null West balloon shifts AddVertex left by actualW so KP[1] stays West in obtuse angle");

            DrawingStandardsRules.PlanObtuseBalloonPlacement(
                0.020, 0.100, 0.012, 0.080, 0.026, 0.297, null, null, out goW, out elbowX, out leftX);
            Check(!goW && leftX >= 0.020 + 0.008 && leftX + 0.026 <= 0.297 - 0.0045
                && DrawingStandardsRules.IsBalloonAngleObtuse(0.020, 0.100, elbowX, 0.080, goW, out cosCheck),
                "near-left-border West request auto-flips to East obtuse placement inside sheet bounds");

            DrawingStandardsRules.PlanObtuseBalloonPlacement(
                0.150, 0.095, 0.149, 0.070, 0.022, 0.297, null, null, out goW, out elbowX, out leftX);
            Check(goW && DrawingStandardsRules.IsBalloonAngleObtuse(0.150, 0.095, elbowX, 0.070, goW, out cosCheck),
                "near-vertical undercut/note request pulled out to guaranteed obtuse angle");

            // 7. FindFlatBottomOpenSlots：45° 底角倒角平底开口槽 + 45° 斜外边不等长槽壁比例 + 非对称倒角与倒角外凸舌片防误判
            var chamferedAndInclinedPlate = new List<DwgEdge> {
                // 底边带一处 20 宽、28 深、底角 2×C2 的平底开口槽：槽口 x=30..50, y=0；槽壁 y=0..26；C2 倒角 (30,26)-(32,28) 与 (48,28)-(50,26)；槽底 x=32..48, y=28
                DwgEdge.Line(0, 0, 30 * mm, 0),
                DwgEdge.Line(50 * mm, 0, 180 * mm, 0),
                DwgEdge.Line(30 * mm, 0, 30 * mm, 26 * mm),
                DwgEdge.Line(30 * mm, 26 * mm, 32 * mm, 28 * mm),
                DwgEdge.Line(32 * mm, 28 * mm, 48 * mm, 28 * mm),
                DwgEdge.Line(48 * mm, 28 * mm, 50 * mm, 26 * mm),
                DwgEdge.Line(50 * mm, 26 * mm, 50 * mm, 0),
                // 左侧带一处外凸 C2 倒角方舌（绝不能误判为开口槽）：x=-15..0, y=40..60
                DwgEdge.Line(0, 0, 0, 40 * mm),
                DwgEdge.Line(0, 40 * mm, -13 * mm, 40 * mm),
                DwgEdge.Line(-13 * mm, 40 * mm, -15 * mm, 42 * mm),
                DwgEdge.Line(-15 * mm, 42 * mm, -15 * mm, 58 * mm),
                DwgEdge.Line(-15 * mm, 58 * mm, -13 * mm, 60 * mm),
                DwgEdge.Line(-13 * mm, 60 * mm, 0, 60 * mm),
                DwgEdge.Line(0, 60 * mm, 0, 120 * mm),
                // 右上为 45° 斜外边：从 (100, 120) 斜切到 (180, 40)（方程 x + y = 220），在 x=120..152 处竖直向下开一处宽 32 的平底槽（槽底 y=62）：
                // 左槽壁 x=120, y=62..100 (长 38mm)；右槽壁 x=152, y=62..68 (长仅 6mm，短长比 6/38 = 0.158 < 0.45！)
                DwgEdge.Line(0, 120 * mm, 100 * mm, 120 * mm),
                DwgEdge.Line(100 * mm, 120 * mm, 120 * mm, 100 * mm),
                DwgEdge.Line(120 * mm, 100 * mm, 120 * mm, 62 * mm),
                DwgEdge.Line(120 * mm, 62 * mm, 152 * mm, 62 * mm),
                DwgEdge.Line(152 * mm, 62 * mm, 152 * mm, 68 * mm),
                DwgEdge.Line(152 * mm, 68 * mm, 180 * mm, 40 * mm),
                DwgEdge.Line(180 * mm, 40 * mm, 180 * mm, 0)
            };
            var round2Slots = DrawingFeatureRules.FindOpenSlots(chamferedAndInclinedPlate, null);
            Check(round2Slots.Count == 2,
                "FindOpenSlots detects 45-deg chamfered flat slot and inclined-edge flat slot while rejecting chamfered tongue (got " + round2Slots.Count + ")");
            var chSlot = round2Slots.FirstOrDefault(g => Math.Abs(g.WidthMm - 20.0) < 0.05);
            Check(chSlot != null && chSlot.Leader.IsFlatBottom
                && chSlot.Leader.ChamferLine1 != null && chSlot.Leader.ChamferLine2 != null
                && Math.Abs(chSlot.Leader.DepthMm - 28.0) < 0.05,
                "45-deg bottom-chamfered slot measures full width 20 and full depth 28");
            var incSlot = round2Slots.FirstOrDefault(g => Math.Abs(g.WidthMm - 32.0) < 0.05);
            Check(incSlot != null && incSlot.Leader.IsFlatBottom
                && Math.Abs(incSlot.Leader.DepthMm - 6.0) < 0.05
                && Math.Abs(incSlot.Leader.Line1.Length * 1000.0 - 6.0) < 0.05,
                "inclined-edge flat slot (wall ratio 6/38=0.158) detected with width 32 and Line1 normalized to 6mm wall");

            // 非对称底角（一侧 C2 倒角、另一侧直角）不误判为对称底角平底槽
            var asymCornerSlot = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 30 * mm, 0),
                DwgEdge.Line(50 * mm, 0, 100 * mm, 0),
                DwgEdge.Line(100 * mm, 0, 100 * mm, 80 * mm),
                DwgEdge.Line(100 * mm, 80 * mm, 0, 80 * mm),
                DwgEdge.Line(0, 80 * mm, 0, 0),
                DwgEdge.Line(30 * mm, 0, 30 * mm, 26 * mm),
                DwgEdge.Line(30 * mm, 26 * mm, 32 * mm, 28 * mm),
                DwgEdge.Line(32 * mm, 28 * mm, 50 * mm, 28 * mm),
                DwgEdge.Line(50 * mm, 28 * mm, 50 * mm, 0)
            };
            Check(DrawingFeatureRules.FindOpenSlots(asymCornerSlot, null).Count == 0,
                "asymmetric one-chamfer/one-sharp step rejected");
        }

        static void TestWave8Round2ReviewBreakAndFix(){
            const double mm = 0.001;

            // 1. 实测模板二进制原生公式 %{pset=4pid=3|R1}（A4-SK图纸.dft / A3-SK图纸.dft 标题栏材料格真实存储格式）、英文 %{Material|R1} 与 GP 作用域重绑
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{pset=4pid=3|R1}") == "%{材料/CP|R1}",
                "rebind canonical %{pset=4pid=3|R1} from SK template title block");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{pset=4,pid=3|G}") == "%{材料/CP|G}",
                "rebind %{pset=4,pid=3|G}");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{Material|R1}") == "%{材料/CP|R1}",
                "rebind English %{Material|R1}");
            Check(DrawingStandardsRules.RebindAssemblyMaterialFormula("%{材料|GP}") == "%{材料/CP|GP}",
                "rebind %{材料|GP}");

            // 2. ClassifyAssemblyRole 反误判：非项目编号螺接铝工装/45#夹具、含1根方管+15个加工件的运动机构、带多子装的完整工位均严禁误判为焊件或纯型材架
            var afAluBoltedFixture = new AssemblyFrameFacts {
                FileStem = "相机支架组件",
                PartName = "相机支架组件",
                TotalLeafCount = 6,
                WeldPlateOrBlockLeafCount = 2,
                StandardOrVendorLeafCount = 4
            };
            afAluBoltedFixture.ChildMaterials.AddRange(new[] { "6061", "6061" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afAluBoltedFixture) == AssemblyDrawingRole.BomAssembly,
                "non-coded bolted 6061 aluminum bracket assembly stays BomAssembly");

            var afAluNoScrews = new AssemblyFrameFacts {
                FileStem = "传感器安装座",
                PartName = "传感器安装座",
                TotalLeafCount = 2,
                WeldPlateOrBlockLeafCount = 2,
                InternalSubPieceLeafCount = 2
            };
            afAluNoScrews.ChildMaterials.AddRange(new[] { "6061", "5083" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afAluNoScrews) == AssemblyDrawingRole.BomAssembly,
                "6061/5083 aluminum multi-plate assembly without screws never misclassified as steel WeldmentFrame");

            var af45SteelBolted = new AssemblyFrameFacts {
                FileStem = "压装夹具",
                PartName = "压装夹具",
                TotalLeafCount = 7,
                WeldPlateOrBlockLeafCount = 3,
                InternalSubPieceLeafCount = 2,
                StandardOrVendorLeafCount = 4
            };
            af45SteelBolted.ChildMaterials.AddRange(new[] { "45#", "45#", "Cr12MoV" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(af45SteelBolted) == AssemblyDrawingRole.BomAssembly,
                "bolted 45#/Cr12MoV fixture with 底板_1/立板_1 + screws stays BomAssembly");

            var afQ235Bolted = new AssemblyFrameFacts {
                FileStem = "气缸过渡座",
                PartName = "气缸过渡座",
                TotalLeafCount = 6,
                WeldPlateOrBlockLeafCount = 2,
                InternalSubPieceLeafCount = 2,
                StandardOrVendorLeafCount = 4
            };
            afQ235Bolted.ChildMaterials.AddRange(new[] { "Q235", "Q235" });
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afQ235Bolted) == AssemblyDrawingRole.BomAssembly,
                "bolted Q235 assembly containing fasteners stays BomAssembly");

            var afTubePlusManyParts = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-03A",
                PartName = "顶升定位组件",
                TotalLeafCount = 24,
                SteelTubeLeafCount = 1,
                DistinctOtherProjectPartCount = 15,
                StandardOrVendorLeafCount = 8
            };
            afTubePlusManyParts.ChildMaterials.Add("Q235");
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afTubePlusManyParts) == AssemblyDrawingRole.BomAssembly,
                "mechanism with 1 steel tube + 15 project machined parts stays BomAssembly (no hasChildSteel tautology)");

            var afFullWorkstation = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-01A",
                PartName = "上料工位",
                StructuralFrameCount = 1,
                TotalLeafCount = 38,
                AluProfileLeafCount = 6,
                DistinctOtherProjectPartCount = 20,
                DistinctOtherProjectSubAsmCount = 3
            };
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afFullWorkstation) == AssemblyDrawingRole.BomAssembly,
                "full workstation with StructuralFrame + 3 subassemblies + 20 machined parts stays BomAssembly");

            var afParentSplitWeld = new AssemblyFrameFacts {
                FileStem = "SK26.01-SD-15-025",
                PartName = "重型支座",
                TotalLeafCount = 3,
                ParentSubPieceLeafCount = 3,
                InternalSubPieceLeafCount = 3,
                StandardOrVendorLeafCount = 0
            };
            Check(DrawingStandardsRules.ClassifyAssemblyRole(afParentSplitWeld) == AssemblyDrawingRole.WeldmentFrame,
                "project-coded assembly split purely into -025-1/-2/-3 sub-pieces without hardware -> WeldmentFrame");

            // 3. 批量队列过滤：总装（工装总装 / -00）上下文不误杀无项目编号的 底板_1.par，焊架上下文仍过滤
            string why;
            Check(DrawingBatch.Custom(@"D:\standalone_nonexistent_dir\底板_1.par", "", out why, new[] { "工装总装" }),
                "底板_1.par under 工装总装 top assembly kept for part drawing");
            Check(DrawingBatch.Custom(@"D:\standalone_nonexistent_dir\底板_1.par", "", out why, new[] { "SK26.01-SD-15-00" }),
                "底板_1.par under -00 top assembly stem kept when topProject empty");
            Check(DrawingBatch.IsStandardOrVendorName(@"D:\std\GB_T 70.1 M6x20.par", "")
                && DrawingBatch.IsStandardOrVendorName(@"D:\work\内六角螺钉M5.par", "")
                && !DrawingBatch.IsStandardOrVendorName(@"D:\work\SK26.01-02-015-气缸安装板.par", ""),
                "IsStandardOrVendorName distinguishes fasteners from project-coded cylinder bracket");

            // 4. 共线斜外边被开口槽截断后（如 014.par）以及对称平顶梯形四角入链后的过约束角度抑制
            var slottedInclined = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 180 * mm, 0),
                DwgEdge.Line(0, 0, 0, 120 * mm),
                DwgEdge.Line(0, 120 * mm, 100 * mm, 120 * mm),
                DwgEdge.Line(100 * mm, 120 * mm, 120 * mm, 100 * mm), // 斜外边共线段 1
                DwgEdge.Line(120 * mm, 100 * mm, 120 * mm, 62 * mm),  // 槽长壁（将被 skipForOrd 剔除，导致 (120,100) 不入 Y 链）
                DwgEdge.Line(120 * mm, 62 * mm, 152 * mm, 62 * mm),
                DwgEdge.Line(152 * mm, 62 * mm, 152 * mm, 68 * mm),
                DwgEdge.Line(152 * mm, 68 * mm, 180 * mm, 40 * mm),   // 斜外边共线段 2
                DwgEdge.Line(180 * mm, 40 * mm, 180 * mm, 0)
            };
            var siSlots = DrawingFeatureRules.FindOpenSlots(slottedInclined, null);
            Check(siSlots.Count == 1, "slottedInclined detects open slot");
            var ordSkip = new HashSet<DwgEdge> { siSlots[0].Leader.Line2 };
            var siOrdEdges = slottedInclined.Where(e => !ordSkip.Contains(e)).ToList();
            var siBox = DrawingPlan.Box(siOrdEdges);
            var siRunH = DrawingPlan.Ordinate(siOrdEdges, true, 1.0, siBox, false, 0.008);
            var siRunV = DrawingPlan.Ordinate(siOrdEdges, false, 1.0, siBox, true, 0.008);
            var openWallExcl = new HashSet<DwgEdge> { siSlots[0].Leader.Line1, siSlots[0].Leader.Line2, siSlots[0].Leader.FloorLine };
            var siAngles = DrawingFeatureRules.FindAngles(slottedInclined, openWallExcl, DrawingPlan.RunCoords(siRunH), DrawingPlan.RunCoords(siRunV));
            Check(siAngles.Count == 0,
                "colinear inclined outer edge split by open slot suppresses over-constrained 45-deg angle when outer corners (100,120)&(180,40) are in X/Y chains (got " + siAngles.Count + ")");

            var symTrap = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 100 * mm, 0),
                DwgEdge.Line(30 * mm, 50 * mm, 70 * mm, 50 * mm),
                DwgEdge.Line(0, 0, 30 * mm, 50 * mm),
                DwgEdge.Line(100 * mm, 0, 70 * mm, 50 * mm)
            };
            var trapBox = DrawingPlan.Box(symTrap);
            var trapH = DrawingPlan.Ordinate(symTrap, true, 1.0, trapBox, false, 0.008);
            var trapV = DrawingPlan.Ordinate(symTrap, false, 1.0, trapBox, true, 0.008);
            Check(DrawingFeatureRules.FindAngles(symTrap, null, DrawingPlan.RunCoords(trapH), DrawingPlan.RunCoords(trapV)).Count == 0,
                "symmetric flat-topped trapezoid with all 4 corners in X/Y chains suppresses over-constrained virtual-apex angle");

            // 5. DwgSpace 标题栏上方至轴测区底边之间的空白带（A4 y∈[48,64] x<269；A3 y∈[50,95] x<375）允许等轴测左下钝角刻字落位，同时严守右边小方框与标题栏禁区
            var a4Sp = new DwgSpace(SheetZones.A4());
            a4Sp.AddView(new[] { 0.215, 0.072, 0.285, 0.162 });
            var a4EngraveBand = new[] { 0.165, 0.051, 0.235, 0.058 };
            Check(a4Sp.InsideAndClearOfViews(a4EngraveBand) && a4Sp.Free(a4EngraveBand),
                "A4 blank band above title block (y=51..58mm, x=165..235mm) open for obtuse engraving shelf");
            Check(!a4Sp.InsideAndClearOfViews(new[] { 0.273, 0.051, 0.289, 0.058 }),
                "A4 right small border box (x>=272mm, y<=61mm) remains blocked");
            Check(!a4Sp.InsideAndClearOfViews(new[] { 0.165, 0.041, 0.235, 0.049 }),
                "A4 title block (y<=43mm) remains blocked");

            var a3Sp = new DwgSpace(SheetZones.A3());
            a3Sp.AddView(new[] { 0.305, 0.102, 0.405, 0.235 });
            var a3EngraveBand = new[] { 0.255, 0.058, 0.345, 0.066 };
            Check(a3Sp.InsideAndClearOfViews(a3EngraveBand) && a3Sp.Free(a3EngraveBand),
                "A3 blank band above title block (y=58..66mm, x=255..345mm) open for obtuse engraving shelf");
            Check(!a3Sp.InsideAndClearOfViews(new[] { 0.380, 0.068, 0.405, 0.076 }),
                "A3 right small border box (x>=378mm, y=62..90mm) remains blocked");

            // 6. 标准开口调整垫片（40×40 垫片开 22mm 宽平底槽，占比 55% > 46%；12×10 传感器垫片开 2.2mm 窄槽）与厚板浅折弯「禁止刨槽折弯」
            var stdUShim40 = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 40 * mm, 0),
                DwgEdge.Line(0, 0, 0, 40 * mm),
                DwgEdge.Line(40 * mm, 0, 40 * mm, 40 * mm),
                DwgEdge.Line(0, 40 * mm, 9 * mm, 40 * mm),
                DwgEdge.Line(31 * mm, 40 * mm, 40 * mm, 40 * mm),
                DwgEdge.Line(9 * mm, 40 * mm, 9 * mm, 14 * mm),
                DwgEdge.Line(9 * mm, 14 * mm, 31 * mm, 14 * mm),
                DwgEdge.Line(31 * mm, 14 * mm, 31 * mm, 40 * mm)
            };
            var shim40Slots = DrawingFeatureRules.FindOpenSlots(stdUShim40, null);
            Check(shim40Slots.Count == 1 && Math.Abs(shim40Slots[0].WidthMm - 22.0) < 0.05,
                "40x40 standard slotted shim with 22mm wide open slot (55% width ratio) detected");

            var miniShim12 = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 12 * mm, 0),
                DwgEdge.Line(0, 0, 0, 10 * mm),
                DwgEdge.Line(12 * mm, 0, 12 * mm, 10 * mm),
                DwgEdge.Line(0, 10 * mm, 4.9 * mm, 10 * mm),
                DwgEdge.Line(7.1 * mm, 10 * mm, 12 * mm, 10 * mm),
                DwgEdge.Line(4.9 * mm, 10 * mm, 4.9 * mm, 4 * mm),
                DwgEdge.Line(4.9 * mm, 4 * mm, 7.1 * mm, 4 * mm),
                DwgEdge.Line(7.1 * mm, 4 * mm, 7.1 * mm, 10 * mm)
            };
            var miniSlots = DrawingFeatureRules.FindOpenSlots(miniShim12, null);
            Check(miniSlots.Count == 1 && Math.Abs(miniSlots[0].WidthMm - 2.2) < 0.05,
                "12x10 sensor shim with 2.2mm narrow open slot detected");

            var heavyShallowBend = new ModelFacts {
                SheetMetal = true, SheetThicknessMm = 4.0, ProcessCategory = DrawingProcessCategory.SheetMetalHeavy,
                Size = new[] { 0.120, 0.080, 0.0055 }
            };
            Check(DrawingStandardsRules.ShouldPlaceNoVGrooveBendNote(heavyShallowBend),
                "t=4mm shallow Z-joggle bent sheet metal (minBox=5.5mm) places 禁止刨槽折弯 note");

            // 7. 45° 斜切铝型材角撑（如 SK26.01-SD-15-018 40×40 斜撑斜口跨 3791.72/3812.93/3846.87 约 55.15mm ≤ 40√2）只留最长外缘主棱 3791.72，以及 40@1:5(8mm) 窄跨度引出文字防挤箭头
            var miterFrameEdges = new List<DwgEdge> {
                DwgEdge.Line(0, 0, 4020 * mm, 0),
                DwgEdge.Line(0, 2440 * mm, 4020 * mm, 2440 * mm),
                DwgEdge.Line(0, 0, 0, 2440 * mm),
                DwgEdge.Line(4020 * mm, 0, 4020 * mm, 2440 * mm),
                DwgEdge.Line(2480 * mm, 0, 2480 * mm, 2440 * mm),
                // 同一根 45° 40×40 斜撑在横梁内缘 (y=2400) 与立柱内缘 (x=3980) 搭接的三条平行斜棱（外长棱 322mm、T 槽棱 292mm、内短棱 265mm）
                DwgEdge.Line(3791.72 * mm, 2400 * mm, 3980 * mm, 2211.72 * mm),
                DwgEdge.Line(3812.93 * mm, 2400 * mm, 3980 * mm, 2232.93 * mm),
                DwgEdge.Line(3846.87 * mm, 2400 * mm, 3980 * mm, 2266.87 * mm),
                DwgEdge.Line(0, 2400 * mm, 4020 * mm, 2400 * mm),
                DwgEdge.Line(3980 * mm, 0, 3980 * mm, 2440 * mm)
            };
            var miterBox = DrawingPlan.Box(miterFrameEdges);
            var miterRun = DrawingPlan.Ordinate(miterFrameEdges, true, 1.0 / 50.0, miterBox, false, 0.0075, 0, null, false, 0.0, true, 0.040);
            var miterCoordsMm = DrawingPlan.RunCoords(miterRun).Select(v => Math.Round(v * 1000.0, 2)).ToList();
            Check(miterCoordsMm.Contains(3791.72) && !miterCoordsMm.Contains(3812.93) && !miterCoordsMm.Contains(3846.87),
                "45-deg mitered 40x40 profile brace keeps outer 3791.72 and drops clustered T-slot miter lines: " + string.Join("/", miterCoordsMm));
            Check(DrawingStyleRules.ShouldBreakNarrowLinearText(0.040, 0.2, "40"),
                "40mm@1:5 (8.0mm paper span) breaks text outside arrow to avoid crowding");
            Check(!DrawingStyleRules.ShouldBreakNarrowLinearText(0.069, 1.0, "69"),
                "69mm@1:1 wide span keeps text centered");

            // 8. 车床轴向阶梯式标注：含双 1.95mm 窄卡簧槽（仿 SK26.01-W1197 传动轴01）时，窄槽宽自动升至 Layer 1、总长升至 Layer 2，防止外折数字与邻段 44.55 / 59.55 碰撞
            var grooveTargets = new List<DwgTarget> {
                new DwgTarget { Coord = -235.0 * mm },
                new DwgTarget { Coord = 127.0 * mm },
                new DwgTarget { Coord = 128.95 * mm },
                new DwgTarget { Coord = 173.5 * mm },
                new DwgTarget { Coord = 175.45 * mm },
                new DwgTarget { Coord = 235.0 * mm }
            };
            var grooveSpans = DrawingLatheRules.PlanSteppedAxial(grooveTargets);
            Check(grooveSpans.Count == 5
                && grooveSpans.Where(s => !s.IsOverall && s.SpanM < 0.010).All(s => s.Layer == 1)
                && grooveSpans.Where(s => !s.IsOverall && s.SpanM >= 0.010).All(s => s.Layer == 0)
                && grooveSpans.Single(s => s.IsOverall).Layer == 2,
                "lathe axial spans with narrow circlip grooves stagger groove widths to Layer 1 and overall to Layer 2");
        }

        static void TestWave9Round3ReviewFixes(){
            // 1. 2mm 薄激光开槽垫片（如 SK26.01-SD-15-015.par：400×80×2mm SUS304，板平面含开口槽导致 X 轴有 4 个平面台阶，但厚度轴 Z 仅 2 个面）：
            // 必须识别为 SheetMetalThin（禁止误套「未注倒角 C0.5/C1」，应出「锐边倒钝、去毛刺」+ 1804-c）
            var slottedThinShim = new ModelFacts {
                SheetMetal = false,
                Size = new[] { 0.400, 0.080, 0.002 },
                Steps = new[] { 4, 2, 2 }
            };
            var shimCat = DrawingStandardsRules.ClassifyProcess(slottedThinShim, new DrawingMeta { FileStem = "SK26.01-SD-15-015", Material = "SUS304不锈钢" });
            Check(shimCat == DrawingProcessCategory.SheetMetalThin,
                "2mm slotted flat .par shim with in-plane slot steps [4,2,2] classified as SheetMetalThin (got " + shimCat + ")");
            Check(DrawingStandardsRules.DefaultUndimensionedChamferMm(shimCat, "A4", 2.0) == 0.0,
                "2mm thin shim forbids default undimensioned chamfer");
            var shimReqs = DrawingStandardsRules.BuildTechRequirements(
                shimCat, DrawingMaterialFamily.StainlessSteel,
                new DrawingMeta { FileStem = "SK26.01-SD-15-015", Material = "SUS304不锈钢" },
                "A4", 2.0, false, false, null);
            Check(shimReqs.Any(r => r.Contains("锐边倒钝")) && !shimReqs.Any(r => r.Contains("未注倒角")),
                "2mm thin shim tech requirements use 锐边倒钝 without 未注倒角");

            // 若在厚度轴上真有 ≥3 个高度台阶（如 2mm 精密台阶垫块），仍保持机加小件
            var steppedThinBlock = new ModelFacts {
                SheetMetal = false,
                Size = new[] { 0.040, 0.020, 0.002 },
                Steps = new[] { 2, 2, 3 }
            };
            Check(DrawingStandardsRules.ClassifyProcess(steppedThinBlock, new DrawingMeta { Material = "SUS304" }) == DrawingProcessCategory.MachinedSmall,
                "2mm part with thickness-axis steps [2,2,3] stays MachinedSmall");

            // 2. 文件名安全提取中文零件名称兜底（纯图号返回空串，图号+中文名提取中文名，纯中文无连字符组件名直接采用）
            Check(DrawingStandardsRules.InferPartNameFromFileStem("SK26.01-W1197 传动轴01") == "传动轴01",
                "InferPartNameFromFileStem extracts 传动轴01 from code+space+Chinese stem");
            Check(DrawingStandardsRules.InferPartNameFromFileStem("按钮盒支架") == "按钮盒支架",
                "InferPartNameFromFileStem keeps pure Chinese stem 按钮盒支架");
            Check(DrawingStandardsRules.InferPartNameFromFileStem("SK26.01-SD-15-014") == "",
                "InferPartNameFromFileStem returns empty for pure project code");
            Check(DrawingStandardsRules.InferPartNameFromFileStem("YF25.07G01-L1-M30-02-003") == "",
                "InferPartNameFromFileStem returns empty for YF project code");

            // 3. 单侧外表面打入内腔主孔的径向交叉孔（仿 YF25.07G01-L1-M30-02-003 衬套块 +X 与 -Y 两个 M4 紧定螺钉孔）：
            // 无底圆盘（BlindLo=false, BlindHi=false），一端贴外框 ±25mm，另一端止于 Ø28 内孔壁 ±13.9mm → 必须记为单侧孔口，使 Choose 旋转 HorzSign=-1 免补第 4 视图同时兼顾 +X 与 -Y 两孔
            var bushingRange = new[] { -0.025, -0.025, 0.0, 0.025, 0.025, 0.021 };
            var bushingFacts = new ModelFacts {
                Size = new[] { 0.050, 0.050, 0.021 },
                FaceArea = new[] { 0.0010, 0.0010, 0.0020 },
                Holes = new[] { 1, 1, 5 },
                Stepped = new[] { false, false, true }
            };
            var mergedHoles = ModelHole.Merge(new List<ModelHole> {
                new ModelHole { Axis = new V3(0, 0, 1), Point = new V3(0, 0, 0), Radius = 0.011, Lo = 0.0, Hi = 0.005 },
                new ModelHole { Axis = new V3(0, 0, 1), Point = new V3(0, 0, 0), Radius = 0.014, Lo = 0.005, Hi = 0.018 },
                new ModelHole { Axis = new V3(0, 0, 1), Point = new V3(0, 0, 0), Radius = 0.01475, Lo = 0.018, Hi = 0.021 },
                new ModelHole { Axis = new V3(1, 0, 0), Point = new V3(0, 0, 0.0105), Radius = 0.00165, Lo = 0.0139, Hi = 0.0250 },
                new ModelHole { Axis = new V3(0, 1, 0), Point = new V3(0, 0, 0.0105), Radius = 0.00165, Lo = -0.0250, Hi = -0.0139 }
            });

            DrawingLayout.Mouths(bushingFacts, mergedHoles, bushingRange);
            Check(bushingFacts.MouthPlus[0] == 1 && bushingFacts.MouthMinus[0] == 0 && bushingFacts.BlindPlus[0] == 1,
                "+X bore-intersecting radial hole counted as one-sided +X mouth");
            Check(bushingFacts.MouthMinus[1] == 1 && bushingFacts.MouthPlus[1] == 0 && bushingFacts.BlindMinus[1] == 1,
                "-Y bore-intersecting radial hole counted as one-sided -Y mouth");

            var bushingViews = DrawingLayout.Choose(bushingFacts);
            var bMain = bushingViews.First(v => v.Role == DwgViewRole.Main);
            var bBelow = bushingViews.FirstOrDefault(v => v.Role == DwgViewRole.Below);
            var bRight = bushingViews.FirstOrDefault(v => v.Role == DwgViewRole.Right);
            Check(bMain.Axis == 2 && bMain.HorzSign == -1 && bushingFacts.BottomBlind == 0
                && bBelow != null && bBelow.Section && bRight != null && !bushingViews.Any(v => v.Extra),
                "Choose rotates HorzSign=-1 so Right faces +X M4, Below (Section A-A) faces -Y M4, BottomBlind=0, Extra=0");

            // 4. 极窄槽宽（如 1.95mm）外折文字偏移距离确保越过外侧箭头尖端与尺寸界线（≥10mm）
            Check(DrawingStyleRules.NarrowLinearBreakDistance("1.95") >= 0.010,
                "NarrowLinearBreakDistance(\"1.95\") >= 10mm clears outward arrow and witness line");
        }
    }
}
