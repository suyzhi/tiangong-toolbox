using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace TianGongCadSuite {
    // 快速出清单（0.12.0）纯逻辑测试：八大类自动判别、加工件筛选、表头推断、标准命名、校验、
    // 以及内嵌公司模板写出《加工件清单.xlsx》（含缩略图）与《编码申请-加工件.xlsx》（含 VLOOKUP 预填缓存值）。
    public static class QuickBomPureTests {
        static int passed;
        static void Check(bool ok, string label) {
            if (!ok) throw new Exception("QuickBomPureTests FAIL: " + label);
            passed++;
        }

        public static void Run() {
            passed = 0;
            TestCategoryClassification();
            TestCategoryParsing();
            TestCustomPartFilter();
            TestRecursiveFolderScan();
            TestHeaderInferenceAndNaming();
            TestValidation();
            TestWorkbenchSyncAndRename();
            TestWorkbenchPropCardAliasAndFallbackSync();
            TestWorkbenchSortFilterAndUndo();
            TestBlankQuantity();
            TestWindowBoundsAndUxRules();
            TestProcessingListXlsx();
            TestCodeRequestXlsxAndDictionaries();
            TestCodeRequestSelection();
            TestSourceMemoryStore();
            TestStandardAuthorRenameAndCategoryBugs();
            Console.WriteLine("QuickBomPureTests PASSED " + passed);
        }

        static void TestCategoryClassification() {
            string why;
            // 1类大焊接件：长度 > 1200mm
            var wBigLen = new BomItem { ModelPath = "SK26.01-SD-15-001.asm", PartName = "主框架", Material = "Q235-B", MaxLengthMm = 1500, MassKg = 45, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(wBigLen, out why) == 1, "weldment >1200mm -> cat 1 (" + why + ")");

            // 1类大焊接件：重量 > 100kg
            var wBigMass = new BomItem { ModelPath = "SK26.01-SD-15-002.asm", PartName = "底座", Material = "Q235-B", MaxLengthMm = 900, MassKg = 125, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(wBigMass, out why) == 1, "weldment >100kg -> cat 1 (" + why + ")");

            // 2类小焊接件：长度 <= 1200mm 且 重量 <= 100kg（按钮盒支架实测 1020mm / 33.8kg）
            var wSmall = new BomItem { ModelPath = "SK26.01-SD-15-009.asm", PartName = "缓存按钮盒支架", Material = "Q235-B", MaxLengthMm = 1020, MassKg = 33.8, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(wSmall, out why) == 2, "button box weldment -> cat 2 (" + why + ")");

            // 3类大板：长度 > 800mm 的机加件
            var bigPlate = new BomItem { ModelPath = "SK26.01-SD-15-020.par", PartName = "安装底板", Material = "45#", SurfaceTreatment = "镀化学镍", MaxLengthMm = 950, MidDimMm = 300, MinThickMm = 20, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(bigPlate, out why) == 3, "machined plate >800mm -> cat 3 (" + why + ")");

            // 4类小机加件：<= 800mm 且厚度 >= 6mm
            var smallMach = new BomItem { ModelPath = "SK26.01-SD-15-021.par", PartName = "固定块", Material = "Q235-B", SurfaceTreatment = "哑光喷塑RAL9003", MaxLengthMm = 300, MidDimMm = 100, MinThickMm = 10, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(smallMach, out why) == 4, "small machined part -> cat 4 (" + why + ")");

            // 5类车床件
            var lathe = new BomItem { ModelPath = "SK26.01-SD-15-022.par", PartName = "定位销轴", Material = "45#", MaxLengthMm = 80, MidDimMm = 20, MinThickMm = 20, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(lathe, out why) == 5, "turning pin shaft -> cat 5 (" + why + ")");

            // 6类钣金：.psm 扩展名
            var psm = new BomItem { ModelPath = "SK26.01-SD-15-023.psm", PartName = "侧盖板", Material = "SUS304", MaxLengthMm = 400, MidDimMm = 200, MinThickMm = 2, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(psm, out why) == 6, ".psm sheet metal -> cat 6 (" + why + ")");

            // 6类钣金：薄板无表面处理要求
            var thinSheet = new BomItem { ModelPath = "SK26.01-SD-15-024.par", PartName = "护罩", Material = "SPCC", MaxLengthMm = 400, MidDimMm = 200, MinThickMm = 2, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(thinSheet, out why) == 6, "thin sheet guard -> cat 6 (" + why + ")");

            // 7类非金属件
            var pom = new BomItem { ModelPath = "SK26.01-SD-15-025.par", PartName = "导向块", Material = "POM", MaxLengthMm = 120, MidDimMm = 40, MinThickMm = 15, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(pom, out why) == 7, "POM part -> cat 7 (" + why + ")");

            // 8类型材 / PC板（覆盖单根型材、型材框架装配体、子件投票、三维 T 型槽、中文前缀 PC）
            var pc = new BomItem { ModelPath = "SK26.01-SD-15-026.par", PartName = "安全围栏PC板", Material = "PC", MaxLengthMm = 600, MidDimMm = 400, MinThickMm = 5, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(pc, out why) == 8, "PC plate -> cat 8 (" + why + ")");
            var alu = new BomItem { ModelPath = "SK26.01-SD-15-027.par", PartName = "40x40铝型材", Material = "6063-T5", MaxLengthMm = 1100, MidDimMm = 40, MinThickMm = 40, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(alu, out why) == 8, "6063 extrusion -> cat 8 (" + why + ")");

            // 重点回归：型材装配体（.asm）绝不能被误判为 1/2 焊接件！
            var profAsmMat = new BomItem { ModelPath = "SK26.01-C10-01.asm", PartName = "线缆架子", Material = "6063-T5", MaxLengthMm = 1400, MassKg = 30, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profAsmMat, out why) == 8, "profile .asm with 6063-T5 -> cat 8, NOT weldment (" + why + ")");
            var profAsmName = new BomItem { ModelPath = "线缆型材架子.asm", PartName = "铝型材框架", Material = "", MaxLengthMm = 1600, MassKg = 40, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profAsmName, out why) == 8, "profile frame .asm -> cat 8, NOT weldment (" + why + ")");
            var profAsmBracket = new BomItem { ModelPath = "SK26.01-XC-002.asm", PartName = "4040型材支架", Material = "", MaxLengthMm = 800, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profAsmBracket, out why) == 8, "profile bracket .asm -> cat 8, NOT weldment (" + why + ")");
            var profAsmByChildren = new BomItem { ModelPath = "SK26.01-XC-003.asm", PartName = "线缆架子", Material = "", AssemblyChildCount = 6, AssemblyProfileChildCount = 4, AssemblyWeldSteelChildCount = 2, MaxLengthMm = 1350, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profAsmByChildren, out why) == 8, "generic-named .asm with profile children -> cat 8 (" + why + ")");
            var profParSpec = new BomItem { ModelPath = "40X40AXR0.5.par", PartName = "立柱", Material = "", MaxLengthMm = 1000, MidDimMm = 40, MinThickMm = 40, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profParSpec, out why) == 8, "40X40AXR0.5 profile filename -> cat 8 (" + why + ")");
            var profParGeom = new BomItem { ModelPath = "SK26.01-XC-005.par", PartName = "横梁", Material = "6061-T6", GeometryIsProfile = true, MaxLengthMm = 900, MidDimMm = 40, MinThickMm = 40, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profParGeom, out why) == 8, "T-slot 3D geometry profile with 6061 -> cat 8 (" + why + ")");
            var profPcCn = new BomItem { ModelPath = "SK26.01-XC-006.par", PartName = "防护护板", Material = "透明PC", MaxLengthMm = 500, MidDimMm = 300, MinThickMm = 5, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profPcCn, out why) == 8, "透明PC material -> cat 8 (" + why + ")");
            var profPcBrown = new BomItem { ModelPath = "SK26.01-XC-007.par", PartName = "视窗封板", Material = "茶色PC", MaxLengthMm = 400, MidDimMm = 300, MinThickMm = 4, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profPcBrown, out why) == 8, "茶色PC material -> cat 8 (" + why + ")");
            var profAngle = new BomItem { ModelPath = "SK26.01-XC-008.par", PartName = "边条", Material = "外购角铝", MaxLengthMm = 600, MidDimMm = 30, MinThickMm = 30, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profAngle, out why) == 8, "外购角铝 -> cat 8 (" + why + ")");

            // 反向护栏：钢方管焊接框架、型材安装板、6063导热板 绝不误判为 8-铝型材
            var steelWeldFrame = new BomItem { ModelPath = "SK26.01-SD-15-030.asm", PartName = "方管型材焊接框架", Material = "Q235-B", MaxLengthMm = 1500, MassKg = 60, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(steelWeldFrame, out why) == 1, "explicit welded steel frame -> cat 1 (" + why + ")");
            var profMountPlate = new BomItem { ModelPath = "SK26.01-SD-15-031.par", PartName = "型材安装板", Material = "6061-T6", SurfaceTreatment = "本色阳极氧化", MaxLengthMm = 120, MidDimMm = 60, MinThickMm = 10, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(profMountPlate, out why) == 4, "型材安装板 (6061-T6) -> cat 4, NOT profile (" + why + ")");
            var heatSink = new BomItem { ModelPath = "SK26.01-SD-15-033.par", PartName = "导热板", Material = "6063-T5（导热板）", MaxLengthMm = 300, MidDimMm = 200, MinThickMm = 15, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(heatSink, out why) == 4, "6063-T5（导热板） -> cat 4, NOT profile (" + why + ")");
            var steelTube = new BomItem { ModelPath = "SK26.01-SD-15-034.par", PartName = "40x40方管", Material = "Q235-B", MaxLengthMm = 600, MidDimMm = 40, MinThickMm = 40, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(steelTube, out why) == 4, "Q235-B 40x40方管 -> cat 4, NOT aluminum profile (" + why + ")");

            // 装配子件汇总测试：忽略螺钉/角件，统计铝型材子件 vs 钢件子件
            var childMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\asm\线缆架子.asm", new List<string> {
                    @"D:\asm\4040立柱.par", @"D:\asm\4040横梁.par", @"D:\asm\连接板.par",
                    @"D:\asm\GB_T 70.1 M8x20 螺钉.par", @"D:\asm\4040角件.par"
                }}
            };
            var itemLookup = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\asm\4040立柱.par", new BomItem { ModelPath = @"D:\asm\4040立柱.par", PartName = "立柱", Material = "6063-T5" } },
                { @"D:\asm\4040横梁.par", new BomItem { ModelPath = @"D:\asm\4040横梁.par", PartName = "横梁", Material = "自制铝型材" } },
                { @"D:\asm\连接板.par", new BomItem { ModelPath = @"D:\asm\连接板.par", PartName = "连接板", Material = "Q235-B" } }
            };
            int sc, pcCnt, wcCnt;
            BomRules.SummarizeAssemblyChildren(@"D:\asm\线缆架子.asm", childMap, itemLookup, out sc, out pcCnt, out wcCnt);
            Check(sc == 3 && pcCnt == 2 && wcCnt == 1, "SummarizeAssemblyChildren ignores fasteners/corner brackets and counts 2 profile vs 1 steel (got " + sc + "/" + pcCnt + "/" + wcCnt + ")");

            // ERP 非金属材料全覆盖回归（过去遗漏的 NYLON / FR-4 / PET / PE白色 / PPSU / 陶瓷 / PUA80 等）
            foreach (string nm in new[] { "NYLON 66黑色", "玻璃纤维FR-4", "PET白色", "PE白色", "PE1000 绿色", "超高分子量聚乙烯", "PPSU（等离子清洗专用）", "99氧化铝陶瓷", "高透玻璃", "PLA-CF and TPU", "PUA80黄色优力胶" }) {
                var nmItem = new BomItem { ModelPath = "SK26.01-NM-001.par", PartName = "零件", Material = nm };
                Check(BomRules.ClassifyCategory(nmItem, out why) == 7, "ERP non-metal '" + nm + "' -> cat 7 (" + why + ")");
            }

            // 车床件增强与误判防护：光轴材料 + 三维回转特征 -> 5；导柱固定块 / 轴承座 -> 4（不误判车床件）
            var shaftMat = new BomItem { ModelPath = "SK26.01-LT-001.par", PartName = "限位杆", Material = "光轴φ20" };
            Check(BomRules.ClassifyCategory(shaftMat, out why) == 5, "光轴φ20 material -> cat 5 (" + why + ")");
            var latheGeom = new BomItem { ModelPath = "SK26.01-LT-002.par", PartName = "压头", Material = "45#", GeometryIsLathe = true };
            Check(BomRules.ClassifyCategory(latheGeom, out why) == 5, "3D lathe geometry -> cat 5 (" + why + ")");
            var pinBlock = new BomItem { ModelPath = "SK26.01-LT-003.par", PartName = "导柱固定块", Material = "45#", MaxLengthMm = 100, MidDimMm = 80, MinThickMm = 30, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(pinBlock, out why) == 4, "导柱固定块 -> cat 4, NOT lathe (" + why + ")");
            var bearingHouse = new BomItem { ModelPath = "SK26.01-LT-004.par", PartName = "轴承座", Material = "45#", MaxLengthMm = 120, MidDimMm = 80, MinThickMm = 50, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(bearingHouse, out why) == 4, "轴承座 -> cat 4, NOT lathe (" + why + ")");

            // 钣金折弯件（L 形折弯导致包围盒最小边 > 6mm）仍应判 6-钣金件
            var bentGuard = new BomItem { ModelPath = "SK26.01-SM-001.par", PartName = "防尘护罩", Material = "SUS304", MaxLengthMm = 300, MidDimMm = 200, MinThickMm = 80, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(bentGuard, out why) == 6, "bent sheet guard with 80mm bbox -> cat 6 (" + why + ")");
            var patternSheet = new BomItem { ModelPath = "SK26.01-SM-002.par", PartName = "踏板", Material = "镀锌花纹板", MaxLengthMm = 600, MidDimMm = 300, MinThickMm = 5, MetricsLoaded = true };
            Check(BomRules.ClassifyCategory(patternSheet, out why) == 6, "镀锌花纹板 -> cat 6 (" + why + ")");
        }

        static void TestCategoryParsing() {
            Check(BomRules.ParseCategory("2") == 2, "parse 2");
            Check(BomRules.ParseCategory("2-焊接小件") == 2, "parse label 2-焊接小件");
            Check(BomRules.ParseCategory("大焊接件") == 1, "parse ERP name 大焊接件");
            Check(BomRules.ParseCategory("铝型材") == 8, "parse ERP name 铝型材");
            Check(BomRules.ErpCategoryName(2) == "焊接小件", "ERP name for 2");
            Check(BomRules.ErpCategoryName(8) == "铝型材", "ERP name for 8");
        }

        static void TestCustomPartFilter() {
            string why;
            Check(BomRules.IsCustomBomPart(@"C:\proj\SK26.01-SD-15-009.asm", "SK26.01", true, out why), "numbered + draft accepted");
            Check(!BomRules.IsCustomBomPart(@"C:\proj\MISUMI-SFJ10.par", "SK26.01", false, out why), "MISUMI rejected");
            Check(!BomRules.IsCustomBomPart(@"C:\proj\GB╱T 70.1 M8x20 螺钉.par", "SK26.01", false, out why), "GB screw rejected");
            Check(!BomRules.IsCustomBomPart(@"C:\Standard Parts\Pin.par", "SK26.01", false, out why), "Standard Parts dir rejected");
            Check(!BomRules.IsCustomBomPart(@"C:\proj\脚底板.par", "SK26.01", false, out why), "unnumbered helper par rejected");
            Check(BomRules.IsCustomBomPart(@"C:\proj\自定义板.par", "SK26.01", true, out why), "paired draft accepted even without SK code");
        }

        static void TestHeaderInferenceAndNaming() {
            var items = new List<BomItem> {
                new BomItem { Selected = true, DrawingNo = "SK26.01-SD-15-009", ProjectNameHint = "SK26.01丰田雷克萨斯金山PACK线", DesignerHint = "苏英治" },
                new BomItem { Selected = true, DrawingNo = "SK26.01-SD-15-010", ProjectNameHint = "SK26.01丰田雷克萨斯金山PACK线", DesignerHint = "苏英治" },
            };
            var h = new BomHeader {
                Customer = "丰田雷克萨斯",
                LineNo = "L2",
                StationNo = "C10",
                SequenceNo = "01",
                IssueDate = new DateTime(2026, 11, 18),
                DeliveryDate = new DateTime(2026, 11, 30)
            };
            BomRules.InferHeader(items, @"C:\work\按钮盒支架", h);
            Check(h.ProjectCode == "SK26.01", "inferred ProjectCode=" + h.ProjectCode);
            Check(h.MechanismNo == "SK26.01-SD-15", "inferred MechanismNo=" + h.MechanismNo);
            Check(h.ProjectName == "丰田雷克萨斯金山PACK线", "inferred ProjectName=" + h.ProjectName);
            Check(h.EngineerName == "苏英治", "inferred EngineerName=" + h.EngineerName);
            Check(h.ListTitle == "按钮盒支架", "inferred ListTitle=" + h.ListTitle);

            string folder = BomRules.SuggestFolderName(h);
            Check(folder == "SK26.01-C10-01-加工件清单（按钮盒支架）-苏英治-20261118", "folder name=" + folder);
            string xlsx = BomRules.SuggestListFileName(h);
            Check(xlsx == "SK26.01-C10-01-加工件清单（按钮盒支架）-苏英治-20261118.xlsx", "list name matches 加工件清单（XXX） format=" + xlsx);
            var hCable = new BomHeader {
                ProjectCode = "SK26.01", StationNo = "C10", SequenceNo = "01",
                ListTitle = "线缆架子", EngineerName = "苏英治", IssueDate = new DateTime(2026, 12, 10)
            };
            Check(BomRules.SuggestListFileName(hCable) == "SK26.01-C10-01-加工件清单（线缆架子）-苏英治-20261210.xlsx",
                "list name matches user sample SK26.01-C10-01-加工件清单（线缆架子）-苏英治-20261210.xlsx");

            // 浏览选目录自动拼标准名（不丢标准格式、不重复套娃、支持盘符根目录）
            string baseDir;
            string browsed = BomRules.ResolveBrowsedOutputFolder(@"D:\交付输出\总目录", h, out baseDir);
            Check(baseDir == @"D:\交付输出\总目录" && browsed == Path.Combine(@"D:\交付输出\总目录", folder),
                "ResolveBrowsedOutputFolder appends standard folder name under picked parent: " + browsed);
            string baseDirSame;
            string browsedSame = BomRules.ResolveBrowsedOutputFolder(browsed, h, out baseDirSame);
            Check(baseDirSame == @"D:\交付输出\总目录" && browsedSame == browsed,
                "ResolveBrowsedOutputFolder avoids double nesting when picked folder already matches standard name");
            string baseRoot;
            string browsedRoot = BomRules.ResolveBrowsedOutputFolder(@"D:\", h, out baseRoot);
            Check(baseRoot == @"D:\" && browsedRoot == Path.Combine(@"D:\", folder),
                "ResolveBrowsedOutputFolder handles drive root cleanly: " + browsedRoot);

            // 「标准命名」一键恢复：保留选定父目录（存在目录直接在其下拼接，手打不存在子目录回退到父目录，旧清单目录替换不套娃）
            string rBase1;
            string rest1 = BomRules.RestoreStandardOutputFolder(@"D:\交付\机器人线缆型材架子", "", @"D:\桌面\src", h, p => p == @"D:\交付\机器人线缆型材架子", out rBase1);
            Check(rBase1 == @"D:\交付\机器人线缆型材架子" && rest1 == Path.Combine(@"D:\交付\机器人线缆型材架子", folder),
                "RestoreStandardOutputFolder appends standard name under existing plain directory");
            string rBase2;
            string rest2 = BomRules.RestoreStandardOutputFolder(@"D:\交付\手打错名", "", @"D:\桌面\src", h, p => false, out rBase2);
            Check(rBase2 == @"D:\交付" && rest2 == Path.Combine(@"D:\交付", folder),
                "RestoreStandardOutputFolder replaces non-existing custom leaf with standard name under same parent");
            string rBase3;
            string rest3 = BomRules.RestoreStandardOutputFolder(@"D:\交付\SK26.01-C10-01-加工件清单（旧名）-苏英治-20261101", "", @"D:\桌面\src", h, p => true, out rBase3);
            Check(rBase3 == @"D:\交付" && rest3 == Path.Combine(@"D:\交付", folder),
                "RestoreStandardOutputFolder replaces existing old list folder without nesting");
            string rBase4;
            string rest4 = BomRules.RestoreStandardOutputFolder(@"D:\交付\外购件清单汇总", @"D:\交付\外购件清单汇总", @"D:\桌面\src", h, p => true, out rBase4);
            Check(rBase4 == @"D:\交付\外购件清单汇总" && rest4 == Path.Combine(@"D:\交付\外购件清单汇总", folder),
                "RestoreStandardOutputFolder keeps remembered baseDir even if baseDir name contains 清单");

            Check(BomXlsxWriter.ExcelSerialDate(new DateTime(2026, 11, 18)) == 46344, "serial date 2026-11-18 == 46344");
            Check(BomXlsxWriter.ExcelSerialDate(new DateTime(2026, 11, 30)) == 46356, "serial date 2026-11-30 == 46356");
        }

        static void TestValidation() {
            var opt = new BomOptions();
            var dup = new List<BomItem> {
                new BomItem { Selected = true, PartName = "A", DrawingNo = "SK26.01-SD-15-009", Material = "Q235-B", Quantity = 1, Category = 2 },
                new BomItem { Selected = true, PartName = "B", DrawingNo = "SK26.01-SD-15-009", Material = "Q235-B", Quantity = 2, Category = 2 }
            };
            var issues = BomRules.Validate(dup, opt);
            Check(issues.Any(i => i.Blocking && i.Message.Contains("图号重复")), "duplicate drawing no blocks export");

            var badQty = new List<BomItem> {
                new BomItem { Selected = true, PartName = "A", DrawingNo = "SK26.01-SD-15-010", Material = "Q235-B", Quantity = 0, Category = 2 }
            };
            Check(BomRules.Validate(badQty, opt).Any(i => i.Blocking && i.Message.Contains("数量")), "qty<=0 blocks export");
        }

        // 1x1 合法 PNG 字节（供缩略图写入测试）
        static readonly byte[] TinyPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        static void TestProcessingListXlsx() {
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-bom-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                var h = new BomHeader {
                    Customer = "丰田雷克萨斯",
                    ProjectCode = "SK26.01",
                    ProjectName = "丰田雷克萨斯PACK线项目",
                    LineNo = "L2",
                    StationNo = "C10",
                    SequenceNo = "01",
                    MechanismNo = "SK26.01-SD-15",
                    ListTitle = "按钮盒支架",
                    EngineerRegion = "上海",
                    EngineerName = "苏英治",
                    IssueDate = new DateTime(2026, 11, 18),
                    DeliveryDate = new DateTime(2026, 11, 30)
                };
                var items = new List<BomItem> {
                    new BomItem { PartName = "缓存按钮盒支架", DrawingNo = "SK26.01-SD-15-009", Material = "Q235-B", Quantity = 10, Category = 2, SurfaceTreatment = "哑光喷塑RAL9003", Batch = "第一批", Priority = "A", ChangeReason = "正常设计", Code = "JF00404493", LookupDrawingNo = "SK26.01-SD-15-009", LookupPartName = "缓存按钮盒支架", ThumbnailPng = TinyPng },
                    new BomItem { PartName = "NG投排按钮盒支架", DrawingNo = "SK26.01-SD-15-010", Material = "Q235-B", Quantity = 10, Category = 2, SurfaceTreatment = "哑光喷塑RAL9003", Batch = "第一批", Priority = "A", ChangeReason = "正常设计", ThumbnailPng = TinyPng }
                };
                string outFile = Path.Combine(tmpDir, "out_list.xlsx");
                BomXlsxWriter.WriteProcessingList(outFile, h, items, new BomOptions { IncludeThumbnails = true });
                Check(File.Exists(outFile) && new FileInfo(outFile).Length > 80000, "list xlsx written");

                using (var z = ZipFile.OpenRead(outFile)) {
                    Check(z.GetEntry("xl/media/image1.png") != null, "company LOGO preserved");
                    Check(z.GetEntry("xl/media/image2.png") != null, "8-category rules image preserved");
                    Check(z.GetEntry("xl/media/thumb_1.png") != null, "thumb_1.png embedded");
                    Check(z.GetEntry("xl/media/thumb_2.png") != null, "thumb_2.png embedded");
                    string sheet = ReadEntry(z, "xl/worksheets/sheet1.xml");
                    string sst = ReadEntry(z, "xl/sharedStrings.xml");
                    string draw = ReadEntry(z, "xl/drawings/drawing1.xml");
                    string wb = ReadEntry(z, "xl/workbook.xml");
                    Check(sheet.Contains("COUNTIF(C:C,\"&lt;&gt;\")-3"), "COUNTIF formula preserved");
                    Check(sheet.Contains("<v>46356</v>") && sheet.Contains("<v>46344</v>"), "Excel serial dates written");
                    Check(sheet.Contains("J5:K5") && sheet.Contains("L5:M5") && sheet.Contains("J14:K14"), "row merges written");
                    Check(sheet.Contains("编制：苏英治"), "footer author updated");
                    Check(sst.Contains("缓存按钮盒支架") && sst.Contains("SK26.01-SD-15-009") && sst.Contains("JF00404493") && sst.Contains("丰田雷克萨斯"), "sharedStrings populated");
                    Check(draw.Contains("rIdThumb1") && draw.Contains("rIdThumb2"), "thumbnail anchors written");
                    Check(wb.Contains("加工件清单!$A$1:$T$14"), "Print_Area expanded to T with thumbs");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestRecursiveFolderScan() {
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-bom-scan-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                // 根目录模型
                File.WriteAllText(Path.Combine(tmpDir, "SK26.01-SD-15-001.par"), "");
                File.WriteAllText(Path.Combine(tmpDir, "SK26.01-SD-15-001.dft"), "");
                File.WriteAllText(Path.Combine(tmpDir, "~$SK26.01-SD-15-001.par"), ""); // 临时锁文件应跳过

                // 二级子文件夹模型
                string subA = Path.Combine(tmpDir, "按钮盒支架");
                string subDeep = Path.Combine(subA, "子组件");
                Directory.CreateDirectory(subDeep);
                File.WriteAllText(Path.Combine(subA, "SK26.01-SD-15-009.asm"), "");
                File.WriteAllText(Path.Combine(subA, "SK26.01-SD-15-009.dft"), "");
                File.WriteAllText(Path.Combine(subDeep, "OK050-01-07A.asm"), "");
                File.WriteAllText(Path.Combine(subDeep, "SK26.01-SD-15-010.psm"), "");

                // 已导出的清单成品目录（应自动跳过，避免重复扫出）
                string exportedDir = Path.Combine(tmpDir, "SK26.01-C10-01-加工件清单（按钮盒支架）-张三-20261121");
                Directory.CreateDirectory(exportedDir);
                File.WriteAllText(Path.Combine(exportedDir, "SK26.01-C10-01-按钮盒支架加工件清单-张三-20261121.xlsx"), "");
                File.WriteAllText(Path.Combine(exportedDir, "SK26.01-SD-15-009.asm"), "");

                // 隐藏目录（应跳过）
                string hiddenDir = Path.Combine(tmpDir, ".hidden");
                Directory.CreateDirectory(hiddenDir);
                File.WriteAllText(Path.Combine(hiddenDir, "SK26.01-SD-15-999.par"), "");

                var topOnly = BomRules.ScanFolderModels(tmpDir, false);
                Check(topOnly.Count == 1 && topOnly[0].EndsWith("SK26.01-SD-15-001.par"), "non-recursive scans only root and skips ~* lock files");

                var all = BomRules.ScanFolderModels(tmpDir, true);
                Check(all.Count == 4, "recursive finds root + nested models, skips exported BOM dir & hidden dir (got " + all.Count + ")");
                Check(BomRules.RelativeSubFolder(tmpDir, Path.Combine(tmpDir, "SK26.01-SD-15-001.par")) == "", "root file relative subfolder is empty");
                Check(BomRules.RelativeSubFolder(tmpDir, Path.Combine(subDeep, "SK26.01-SD-15-010.psm")) == Path.Combine("按钮盒支架", "子组件"), "nested relative subfolder matches");
                Check(BomRules.PickTopProject(all) == "SK26.01", "PickTopProject prefers SK26.01 with .dft over OK050");
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestWorkbenchSyncAndRename() {
            // 1. 扩展属性去重（不重复显示核心 6 列）
            var extras = WorkbenchRules.ExtraPropFields(PropCardFields.Default);
            Check(!extras.Contains("零件名称") && !extras.Contains("图号") && !extras.Contains("数量") && !extras.Contains("表面处理"), "core shared prop fields deduplicated from extra columns");
            Check(extras.Contains("设计") && extras.Contains("项目名称") && extras.Contains("总装配图号"), "non-core prop card fields kept");

            // 2. .asm 使用「零件名」键映射 + 修改属性实时联动到 BOM 和改名模板
            var asmBom = new BomItem { ModelPath = @"D:\proj\旧支架.asm", PartName = "旧支架", DrawingNo = "旧支架", Material = "Q235-B", Quantity = 1 };
            asmBom.RawCustomProps["零件名"] = "旧支架";
            asmBom.RawCustomProps["图号"] = "SK26.01-SD-15-009";
            var parBom = new BomItem { ModelPath = @"D:\proj\小板.par", PartName = "小板", DrawingNo = "小板", Material = "45#", Quantity = 2 };
            parBom.RawCustomProps["零件名称"] = "定位小板";

            var existingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                @"D:\proj\旧支架.asm", @"D:\proj\旧支架.dft", @"D:\proj\旧支架.cfg",
                @"D:\proj\小板.par", @"D:\proj\小板.dft", @"D:\proj\已存在.dft"
            };
            Func<string, bool> exists = p => existingFiles.Contains(p);

            var rAsm = WorkbenchRules.CreateRow(asmBom, exists);
            var rPar = WorkbenchRules.CreateRow(parBom, exists);
            Check(rAsm.HasCfgFollower && rAsm.Bom.HasDraft == false, "fake path exists check sets HasCfgFollower");
            Check(rAsm.DraftDisplay == "缺 .dft (+.cfg)" || rAsm.DraftDisplay == "有+.cfg", "draft display includes cfg note");
            Check(rAsm.PropKeyFor("零件名称") == "零件名", ".asm maps 零件名称 to existing 零件名");
            Check(rPar.PropKeyFor("零件名称") == "零件名称", ".par maps 零件名称 to 零件名称");

            // 修改属性：实时同步到 Bom + 标脏 + 模板立即可用（未写入前就能用！）
            rAsm.SetPropValue("零件名称", "缓存按钮盒支架");
            rAsm.SetPropValue("表面处理", "哑光喷塑RAL9003");
            Check(rAsm.PropDirty && rAsm.IsPropEdited("零件名称") && rAsm.Bom.PartName == "缓存按钮盒支架", "editing 零件名称 marks Prop dirty and syncs Bom.PartName");
            var asmWrites = WorkbenchRules.CollectPropWrites(rAsm, PropCardFields.Default, true);
            Check(asmWrites.Any(kv => kv.Key == "零件名" && kv.Value == "缓存按钮盒支架"), "CollectPropWrites writes 零件名 without creating duplicate 零件名称");
            Check(!asmWrites.Any(kv => kv.Key == "零件名称"), "CollectPropWrites avoids duplicate 零件名称 on .asm");

            // 模板生成直接读取表里刚改的新值
            var miss = new List<string>();
            string tplOut = RenameRules.Template("{图号}-{零件名称}", rAsm.Rename.OldBase, 1, rAsm.EffectiveTemplateProps(), miss);
            Check(miss.Count == 0 && tplOut == "SK26.01-SD-15-009-缓存按钮盒支架", "live template uses unsaved edited properties (got " + tplOut + ")");

            // 一键「用图号 → 填新文件名」与跟随 .dft / .cfg 冲突检测
            var list = new List<WorkbenchRow> { rAsm, rPar };
            int synced = WorkbenchRules.SyncDrawingNoToNewName(list);
            Check(synced == 2 && rAsm.Rename.NewBase == "旧支架" == false || rAsm.Bom.DrawingNo.Length > 0, "SyncDrawingNoToNewName ran");
            rAsm.SetPropValue("图号", "SK26.01-SD-15-009");
            WorkbenchRules.SyncDrawingNoToNewName(new[] { rAsm });
            Check(rAsm.Rename.NewBase == "SK26.01-SD-15-009" && rAsm.RenameChanged, "SyncDrawingNoToNewName sets NewBase to DrawingNo");

            // 测试跟随 .dft 撞上磁盘上已有的 已存在.dft
            rPar.Rename.SetNewBase("已存在");
            int probs;
            var batch = WorkbenchRules.BuildAndValidateRenameBatch(list, true, exists, out probs);
            Check(batch.Count == 5, "batch includes 2 masters + 2 .dft + 1 .cfg = 5 rows (got " + batch.Count + ")");
            Check(probs > 0 && rPar.RenameProblem.Contains(".dft"), "companion .dft collision bubbles to master row: " + rPar.RenameProblem);

            // 修正冲突后校验通过，并验证改名后路径同步保留未写入的属性卡修改
            rPar.Rename.SetNewBase("SK26.01-SD-15-010");
            batch = WorkbenchRules.BuildAndValidateRenameBatch(list, true, exists, out probs);
            Check(probs == 0, "no rename problems after fixing collision (got " + probs + ")");

            var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\旧支架.asm", @"D:\proj\SK26.01-SD-15-009.asm" },
                { @"D:\proj\旧支架.dft", @"D:\proj\SK26.01-SD-15-009.dft" },
                { @"D:\proj\旧支架.cfg", @"D:\proj\SK26.01-SD-15-009.cfg" },
                { @"D:\proj\小板.par", @"D:\proj\SK26.01-SD-15-010.par" },
                { @"D:\proj\小板.dft", @"D:\proj\SK26.01-SD-15-010.dft" }
            };
            existingFiles.Add(@"D:\proj\SK26.01-SD-15-009.asm");
            existingFiles.Add(@"D:\proj\SK26.01-SD-15-009.dft");
            existingFiles.Add(@"D:\proj\SK26.01-SD-15-009.cfg");
            existingFiles.Add(@"D:\proj\SK26.01-SD-15-010.par");
            existingFiles.Add(@"D:\proj\SK26.01-SD-15-010.dft");
            WorkbenchRules.ApplyRenamedPaths(list, moved, exists);
            Check(rAsm.Rename.Path == @"D:\proj\SK26.01-SD-15-009.asm" && !rAsm.RenameChanged, "ApplyRenamedPaths updates Rename.Path and clears Changed");
            Check(rAsm.Prop.Path == @"D:\proj\SK26.01-SD-15-009.asm" && rAsm.PropDirty, "ApplyRenamedPaths updates Prop.Path and preserves unsaved edits");
            Check(rAsm.Bom.ModelPath == @"D:\proj\SK26.01-SD-15-009.asm" && rAsm.Bom.DraftPath == @"D:\proj\SK26.01-SD-15-009.dft", "ApplyRenamedPaths updates Bom model & draft paths");

            // 一键「用文件名 → 填图号」
            WorkbenchRules.SyncFileNameToDrawingNo(new[] { rPar });
            Check(rPar.Bom.DrawingNo == "SK26.01-SD-15-010" && rPar.IsPropEdited("图号"), "SyncFileNameToDrawingNo updates both Bom.DrawingNo and Prop 图号");
        }

        static void TestWorkbenchPropCardAliasAndFallbackSync() {
            Func<string, bool> noExist = p => false;
            var hostCardFields = new HashSet<string>(new[] {
                "图号", "零件名", "作者", "数量", "表面处理", "项目名称", "优先等级", "批次", "版本号", "零件八大类"
            }, StringComparer.OrdinalIgnoreCase);

            // 场景 1：精确复现现场 bug —— SK零件.par 模板自带空白「零件名称」「图号」「数量」「批次」「优先等级」「加工优先等级」，
            // 用户配置 propcard-fields.tsv 含「零件名」「作者」「优先等级」「加工优先等级」等，在表里只改了 零件名称/表面处理/作者/项目名称，
            // 图号/数量/批次/优先等级 沿用表里已显示的默认值/文件名/实例数。
            var userFields = new List<string> {
                "零件名", "作者", "项目名称", "表面处理", "优先等级", "加工优先等级",
                "批次", "版本号1", "数量", "图号", "子装配体图号", "总装配图号"
            };
            var bom = new BomItem {
                Selected = true,
                ModelPath = @"D:\proj\SK26.01-SD-15-016.par",
                DrawingNo = "SK26.01-SD-15-016",
                PartName = "SK26.01-SD-15-016",
                Material = "PA6G 蓝色",
                OccCount = 18,
                Quantity = 18,
                Batch = "第一批",
                Priority = "A"
            };
            bom.RawCustomProps["项目名称"] = "";
            bom.RawCustomProps["设计"] = "";
            bom.RawCustomProps["零件名称"] = "";
            bom.RawCustomProps["表面处理"] = "";
            bom.RawCustomProps["数量"] = "";
            bom.RawCustomProps["优先等级"] = "";
            bom.RawCustomProps["加工优先等级"] = "";
            bom.RawCustomProps["批次"] = "";
            bom.RawCustomProps["版本号1"] = "";
            bom.RawCustomProps["图号"] = "";
            bom.RawCustomProps["子装配体图号"] = "";
            bom.RawCustomProps["总装配图号"] = "";

            var row = WorkbenchRules.CreateRow(bom, noExist);
            // 未手动改任何格时，勾选行即可识别出 图号/数量/批次/优先等级 尚未写入文件，且不把纯图号文件名回退当成可自动写入的零件名
            Check(WorkbenchRules.HasUnsyncedCoreProps(row, userFields, hostCardFields), "checked row with empty template props detects unsynced core defaults");
            Check(WorkbenchRules.IsFieldUnsynced(row, "图号", userFields, hostCardFields), "empty 图号 with filename fallback is marked unsynced");
            Check(WorkbenchRules.IsFieldUnsynced(row, "批次", userFields, hostCardFields), "empty 批次 with 第一批 default is marked unsynced");
            Check(WorkbenchRules.IsFieldUnsynced(row, "优先等级", userFields, hostCardFields), "empty 优先等级 with A default is marked unsynced");
            Check(WorkbenchRules.IsFieldUnsynced(row, "数量", userFields, hostCardFields), "empty 数量 with OccCount fallback is marked unsynced");
            Check(!WorkbenchRules.IsFieldUnsynced(row, "零件名称", userFields, hostCardFields), "bare company drawing-no filename fallback is NOT auto-stamped into 零件名");

            row.SetPropValue("零件名称", "V型块");
            row.SetPropValue("表面处理", "无");
            row.SetPropValue("作者", "苏英治");
            row.SetPropValue("项目名称", "丰田雷克萨斯PACK线项目");

            HashSet<string> ow;
            var writes = WorkbenchRules.CollectPropWrites(row, userFields, true, hostCardFields, true, out ow);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in writes) map[kv.Key] = kv.Value;

            Check(map.ContainsKey("零件名") && map["零件名"] == "V型块" && ow.Contains("零件名"), "writes non-empty 零件名=V型块 for TianGong Property.xml (never empty from fillMissing!)");
            Check(map.ContainsKey("零件名称") && map["零件名称"] == "V型块" && ow.Contains("零件名称"), "also writes 零件名称=V型块 for SK drawing title block");
            Check(map.ContainsKey("图号") && map["图号"] == "SK26.01-SD-15-016" && ow.Contains("图号"), "writes displayed fallback 图号=SK26.01-SD-15-016 and marks overwriteable");
            Check(map.ContainsKey("数量") && map["数量"] == "18" && ow.Contains("数量"), "writes displayed OccCount 数量=18 and marks overwriteable");
            Check(map.ContainsKey("表面处理") && map["表面处理"] == "无" && ow.Contains("表面处理"), "writes 表面处理=无");
            Check(map.ContainsKey("批次") && map["批次"] == "第一批" && ow.Contains("批次"), "writes displayed default 批次=第一批 and marks overwriteable");
            Check(map.ContainsKey("优先等级") && map["优先等级"] == "A" && ow.Contains("优先等级"), "writes displayed default 优先等级=A and marks overwriteable");
            Check(map.ContainsKey("加工优先等级") && map["加工优先等级"] == "A" && ow.Contains("加工优先等级"), "also syncs sibling 加工优先等级=A");
            Check(map.ContainsKey("作者") && map["作者"] == "苏英治" && ow.Contains("作者"), "writes 作者=苏英治");
            Check(map.ContainsKey("项目名称") && map["项目名称"] == "丰田雷克萨斯PACK线项目" && ow.Contains("项目名称"), "writes 项目名称");

            // 写回提交后，所有核心属性均已与文件同步，不再反复提示写入
            row.Prop.Committed(writes);
            Check(!row.PropDirty, "PropDirty cleared after Committed");
            Check(!WorkbenchRules.HasUnsyncedCoreProps(row, userFields, hostCardFields), "HasUnsyncedCoreProps becomes false after Committed");
            HashSet<string> owAfter;
            Check(WorkbenchRules.CollectPropWrites(row, userFields, true, hostCardFields, true, out owAfter).Count == 0, "second CollectPropWrites returns 0 after commit");

            // 场景 2：同事未改过 propcard-fields.tsv（使用默认 PropCardFields.Default，只有「零件名称」没有「零件名」），
            // 但机器上有天工 Property.xml（含「零件名」）—— 改「零件名称」依然同时写入「零件名」与「零件名称」！
            var defaultColleagueBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-020.par", DrawingNo = "SK26.01-SD-15-020", PartName = "压块", Quantity = 2
            };
            defaultColleagueBom.RawCustomProps["零件名称"] = "";
            defaultColleagueBom.RawCustomProps["图号"] = "";
            var rCol = WorkbenchRules.CreateRow(defaultColleagueBom, noExist);
            rCol.SetPropValue("零件名称", "压块");
            HashSet<string> owCol;
            var wCol = WorkbenchRules.CollectPropWrites(rCol, PropCardFields.Default, true, hostCardFields, true, out owCol);
            Check(wCol.Any(kv => kv.Key == "零件名" && kv.Value == "压块") && owCol.Contains("零件名"), "default config + host Property.xml still writes 零件名");
            Check(wCol.Any(kv => kv.Key == "零件名称" && kv.Value == "压块") && owCol.Contains("零件名称"), "default config + host Property.xml also writes 零件名称");

            // 场景 3：旧版只写进了 零件名称="V型块"，零件名/图号/批次/优先等级 全空，用户重开工作台后无需再改任何格即可一键同步
            var legacyBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-016.par", DrawingNo = "SK26.01-SD-15-016", PartName = "V型块", Quantity = 18
            };
            legacyBom.RawCustomProps["零件名称"] = "V型块";
            legacyBom.RawCustomProps["图号"] = "";
            legacyBom.RawCustomProps["批次"] = "";
            legacyBom.RawCustomProps["优先等级"] = "";
            legacyBom.RawCustomProps["数量"] = "18";
            var rLegacy = WorkbenchRules.CreateRow(legacyBom, noExist);
            Check(!rLegacy.PropDirty, "legacy row not marked PropDirty on load (ConfirmDiscard stays silent)");
            Check(WorkbenchRules.HasUnsyncedCoreProps(rLegacy, userFields, hostCardFields), "legacy row with missing 零件名/图号/批次/优先等级 detected as unsynced");
            HashSet<string> owLeg;
            var wLeg = WorkbenchRules.CollectPropWrites(rLegacy, userFields, false, hostCardFields, true, out owLeg);
            Check(wLeg.Any(kv => kv.Key == "零件名" && kv.Value == "V型块"), "syncs existing 零件名称=V型块 into missing 零件名 without manual re-edit");
            Check(wLeg.Any(kv => kv.Key == "图号" && kv.Value == "SK26.01-SD-15-016"), "syncs filename 图号 without manual re-edit");
            Check(wLeg.Any(kv => kv.Key == "批次" && kv.Value == "第一批"), "syncs 批次=第一批 without manual re-edit");
            Check(wLeg.Any(kv => kv.Key == "优先等级" && kv.Value == "A"), "syncs 优先等级=A without manual re-edit");

            // 场景 4：文件同时有 零件名称="" 和 零件名="旧V型块" —— 读取优先非空别名，修改与撤销均正确
            var dualBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-021.par", DrawingNo = "SK26.01-SD-15-021", PartName = "旧V型块", Quantity = 1
            };
            dualBom.RawCustomProps["零件名称"] = "";
            dualBom.RawCustomProps["零件名"] = "旧V型块";
            var rDual = WorkbenchRules.CreateRow(dualBom, noExist);
            Check(rDual.PropKeyFor("零件名称") == "零件名", "PropKeyFor prefers non-empty alias 零件名 over empty 零件名称");
            Check(rDual.PropKeyFor("零件名") == "零件名", "PropKeyFor is symmetric for 零件名 and 零件名称");
            rDual.SetPropValue("零件名称", "新V型块");
            rDual.RevertAllEdits();
            Check(rDual.Bom.PartName == "旧V型块" && rDual.GetPropValue("零件名称") == "旧V型块", "RevertAllEdits restores non-empty alias value 旧V型块");

            // 场景 5：锁定标准件绝不触发同步写入
            var lockedBom = new BomItem { Selected = true, ModelPath = @"C:\Standard Parts\M8.par", DrawingNo = "M8", PartName = "螺钉", Quantity = 4 };
            var rLocked = WorkbenchRules.CreateRow(lockedBom, noExist);
            Check(!WorkbenchRules.HasUnsyncedCoreProps(rLocked, userFields, hostCardFields), "locked standard part never marked unsynced");
            HashSet<string> owLocked;
            Check(WorkbenchRules.CollectPropWrites(rLocked, userFields, true, hostCardFields, true, out owLocked).Count == 0, "locked standard part produces 0 writes");

            // 场景 6：文件同时存在旧模板键「零件名称=线槽架子总装配」「加工优先等级=A」与天工属性卡新改的「零件名=213」「优先等级=B」
            // 配置了 hostCardFields（Property.xml）时，读取与回显必须优先天工属性卡键「零件名」「优先等级」
            var ordName = WorkbenchRules.OrderedAliasGroup("零件名称", hostCardFields);
            Check(ordName.Length == 2 && ordName[0] == "零件名" && ordName[1] == "零件名称", "OrderedAliasGroup puts host Property.xml key 零件名 first");
            var ordPrio = WorkbenchRules.OrderedAliasGroup("优先等级", hostCardFields);
            Check(ordPrio.Length == 2 && ordPrio[0] == "优先等级" && ordPrio[1] == "加工优先等级", "OrderedAliasGroup puts host Property.xml key 优先等级 first");

            var conflictBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\线槽架子总装配.asm", DrawingNo = "线槽架子总装配", PartName = "213", Quantity = 1, Priority = "B"
            };
            conflictBom.RawCustomProps["零件名称"] = "线槽架子总装配";
            conflictBom.RawCustomProps["零件名"] = "213";
            conflictBom.RawCustomProps["加工优先等级"] = "A";
            conflictBom.RawCustomProps["优先等级"] = "B";
            var rConflict = WorkbenchRules.CreateRow(conflictBom, noExist, hostCardFields);
            Check(rConflict.PropKeyFor("零件名称") == "零件名" && rConflict.GetPropValue("零件名称") == "213",
                "WorkbenchRow reads host Property.xml key 零件名='213' over stale 零件名称='线槽架子总装配'");
            Check(rConflict.PropKeyFor("优先等级") == "优先等级" && rConflict.GetPropValue("优先等级") == "B",
                "WorkbenchRow reads host Property.xml key 优先等级='B' over stale 加工优先等级='A'");
            // 若属性卡里的「零件名」为空，仍回退读取非空的「零件名称」
            conflictBom.RawCustomProps["零件名"] = "";
            var rFallback = WorkbenchRules.CreateRow(conflictBom, noExist, hostCardFields);
            Check(rFallback.GetPropValue("零件名称") == "线槽架子总装配", "empty host key 零件名 cleanly falls back to non-empty 零件名称");

            // 场景 7：MergeExternalProps 从天工外部刷新最新属性（保留未写入编辑，更新未编辑字段并优先 hostCardFields）
            rConflict.SetPropValue("批次", "第三批"); // 用户尚未写入的编辑
            var freshFromCad = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "零件名称", "线槽架子总装配" },
                { "零件名", "新线槽架子999" },
                { "图号", "SK26.01-XC-001" },
                { "数量", "4" },
                { "批次", "第一批" },
                { "优先等级", "C" },
                { "加工优先等级", "A" }
            };
            Check(rConflict.MergeExternalProps(freshFromCad, "AL6063", "苏英治", ""), "MergeExternalProps detects external updates");
            Check(rConflict.GetPropValue("零件名称") == "新线槽架子999" && rConflict.Bom.PartName == "新线槽架子999", "MergeExternalProps updates PartName from host key 零件名");
            Check(rConflict.GetPropValue("图号") == "SK26.01-XC-001" && rConflict.Bom.DrawingNo == "SK26.01-XC-001", "MergeExternalProps updates DrawingNo");
            Check(rConflict.GetPropValue("数量") == "4" && rConflict.Bom.Quantity == 4, "MergeExternalProps updates Quantity");
            Check(rConflict.GetPropValue("优先等级") == "C" && rConflict.Bom.Priority == "C", "MergeExternalProps updates Priority from host key 优先等级");
            Check(rConflict.Bom.Material == "AL6063", "MergeExternalProps updates Material");
            Check(rConflict.IsPropEdited("批次") && rConflict.GetPropValue("批次") == "第三批", "MergeExternalProps preserves pending unsaved edit on 批次");
            // 若天工侧的批次也更新为「第三批」，自动消脏
            freshFromCad["批次"] = "第三批";
            Check(rConflict.MergeExternalProps(freshFromCad, "AL6063", "苏英治", "") && !rConflict.IsPropEdited("批次") && !rConflict.PropDirty,
                "MergeExternalProps clears dirty flag when CAD catches up to edited value");

            // 场景 8：回归「材料字段修改后写入属性卡但零件材料不变」
            // 8a. 标准 SK 零件仅修改材料（#45 -> SUS304不锈钢）：必须标脏、触发材料写入、不凭空造 Custom「材料」、支持撤销/恢复/清空与提交消脏
            var matOnlyBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\阀片铭牌-Y1V06.par",
                DrawingNo = "阀片铭牌-Y1V06", PartName = "阀片铭牌", Material = "#45",
                BaselineMaterial = "#45", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            matOnlyBom.RawCustomProps["零件名"] = "阀片铭牌";
            matOnlyBom.RawCustomProps["零件名称"] = "阀片铭牌";
            matOnlyBom.RawCustomProps["图号"] = "阀片铭牌-Y1V06";
            matOnlyBom.RawCustomProps["数量"] = "1";
            matOnlyBom.RawCustomProps["批次"] = "第一批";
            matOnlyBom.RawCustomProps["优先等级"] = "A";
            matOnlyBom.RawCustomProps["加工优先等级"] = "A";
            var rMat = WorkbenchRules.CreateRow(matOnlyBom, noExist, hostCardFields);
            string matWrite;
            Check(!rMat.PropDirty && !rMat.IsMaterialEdited && !WorkbenchRules.TryCollectMaterialWrite(rMat, true, out matWrite),
                "unchanged material is not dirty and produces no material write");
            var snapBeforeMat = rMat.CaptureSnapshot();
            rMat.SetMaterial("SUS304不锈钢");
            Check(rMat.IsMaterialEdited && rMat.PropDirty && rMat.Bom.Material == "SUS304不锈钢",
                "editing Material marks IsMaterialEdited and PropDirty");
            Check(WorkbenchRules.TryCollectMaterialWrite(rMat, false, out matWrite) && matWrite == "SUS304不锈钢",
                "TryCollectMaterialWrite returns SUS304不锈钢 even when only Material changed");
            HashSet<string> owMatStd;
            var wMatStd = WorkbenchRules.CollectPropWrites(rMat, userFields, false, hostCardFields, true, out owMatStd);
            Check(!wMatStd.Any(kv => kv.Key == "材料" || kv.Key == "Material"),
                "standard SK part without Custom 材料 does not create spurious Custom 材料");
            // Undo 快照恢复清除材料编辑态
            rMat.RestoreSnapshot(snapBeforeMat);
            Check(!rMat.IsMaterialEdited && !rMat.PropDirty && rMat.Bom.Material == "#45",
                "RestoreSnapshot reverts Material and MaterialEdited");
            // 外部刷新保留未写入材料修改，外部追平后消脏
            rMat.SetMaterial("SUS304不锈钢");
            Check(!rMat.MergeExternalProps(matOnlyBom.RawCustomProps, "#45", "", "") && rMat.IsMaterialEdited && rMat.Bom.Material == "SUS304不锈钢",
                "MergeExternalProps preserves pending Material edit when CAD still has #45");
            Check(rMat.MergeExternalProps(matOnlyBom.RawCustomProps, "SUS304不锈钢", "", "") && !rMat.IsMaterialEdited && !rMat.PropDirty,
                "MergeExternalProps clears MaterialEdited once CAD catches up to SUS304不锈钢");
            // 显式清空材料也会触发材料写入，RevertAllEdits 可撤销回原材料
            rMat.SetMaterial("");
            Check(rMat.IsMaterialEdited && WorkbenchRules.TryCollectMaterialWrite(rMat, false, out matWrite) && matWrite == "",
                "explicitly clearing Material schedules empty material write");
            rMat.RevertAllEdits();
            Check(!rMat.IsMaterialEdited && !rMat.PropDirty && rMat.Bom.Material == "SUS304不锈钢",
                "RevertAllEdits restores committed Material");
            // CommitMaterial 同步更新 Prop.Material / Bom.Material / BaselineMaterial 并清脏
            rMat.SetMaterial("Q235-B");
            rMat.CommitMaterial("Q235-B");
            Check(!rMat.IsMaterialEdited && !rMat.PropDirty && rMat.Prop.Material == "Q235-B" && rMat.Bom.BaselineMaterial == "Q235-B",
                "CommitMaterial updates Prop.Material and BaselineMaterial and clears dirty");

            // 8b. 文件原本带有 Custom「材料」键或配置列包含「材料」时：同步写入 Custom「材料」且 ExtraPropFields 不产生重复列
            var customMatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-MAT-001.asm",
                DrawingNo = "SK26.01-MAT-001", PartName = "支架", Material = "#45",
                BaselineMaterial = "#45", BaselineMaterialLoaded = true, Quantity = 1
            };
            customMatBom.RawCustomProps["材料"] = "#45";
            var rCustMat = WorkbenchRules.CreateRow(customMatBom, noExist, hostCardFields);
            rCustMat.SetMaterial("Q235-B");
            HashSet<string> owCustMat;
            var wCustMat = WorkbenchRules.CollectPropWrites(rCustMat, userFields, false, hostCardFields, true, out owCustMat);
            Check(wCustMat.Any(kv => kv.Key == "材料" && kv.Value == "Q235-B") && owCustMat.Contains("材料"),
                "part with existing Custom 材料 syncs Custom 材料 alongside MechanicalModeling");
            var extrasWithMat = WorkbenchRules.ExtraPropFields(new[] { "材料", "Material", "零件名称", "项目名称" });
            Check(extrasWithMat.Count == 1 && extrasWithMat[0] == "项目名称",
                "ExtraPropFields deduplicates 材料/Material alongside core columns");

            // 8c. 装配记忆恢复了上次表格修改的材料（Bom.Material=SUS304不锈钢，BaselineMaterial=#45）时：
            //     不触发关闭确认（PropDirty=false），但 IsMaterialUnsynced=true，点「写入属性」时会自动补写到零件！
            var memMatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\阀片铭牌-Y1V07.par",
                DrawingNo = "阀片铭牌-Y1V07", PartName = "阀片铭牌", Material = "SUS304不锈钢",
                BaselineMaterial = "#45", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            memMatBom.RawCustomProps["零件名"] = "阀片铭牌";
            memMatBom.RawCustomProps["图号"] = "阀片铭牌-Y1V07";
            memMatBom.RawCustomProps["数量"] = "1";
            memMatBom.RawCustomProps["批次"] = "第一批";
            memMatBom.RawCustomProps["优先等级"] = "A";
            var rMemMat = WorkbenchRules.CreateRow(memMatBom, noExist, hostCardFields);
            Check(rMemMat.Prop.Material == "#45" && !rMemMat.PropDirty && WorkbenchRules.IsMaterialUnsynced(rMemMat),
                "memory-restored Material override keeps true CAD baseline in Prop.Material and flags IsMaterialUnsynced");
            Check(WorkbenchRules.HasUnsyncedCoreProps(rMemMat, userFields, hostCardFields),
                "HasUnsyncedCoreProps detects memory-restored unsynced Material");
            Check(WorkbenchRules.TryCollectMaterialWrite(rMemMat, true, out matWrite) && matWrite == "SUS304不锈钢",
                "TryCollectMaterialWrite collects memory-restored Material SUS304不锈钢 for write");
            // 锁定标准件即使修改材料也不标脏、不触发写入
            rLocked.SetMaterial("SUS304不锈钢");
            Check(!rLocked.IsMaterialEdited && !rLocked.PropDirty && !WorkbenchRules.TryCollectMaterialWrite(rLocked, true, out matWrite),
                "locked standard part never marks Material dirty or schedules Material write");

            // 8d. 已有大小写变体 Custom["MATERIAL"]（外部导入件常见）：改材与清空都必须同步覆盖该原键，杜绝清空后旧材料反弹
            var upperMatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\imported.par",
                DrawingNo = "imported", PartName = "导入件", Material = "#45",
                BaselineMaterial = "#45", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            upperMatBom.RawCustomProps["零件名"] = "导入件";
            upperMatBom.RawCustomProps["图号"] = "imported";
            upperMatBom.RawCustomProps["数量"] = "1";
            upperMatBom.RawCustomProps["批次"] = "第一批";
            upperMatBom.RawCustomProps["优先等级"] = "A";
            upperMatBom.RawCustomProps["MATERIAL"] = "#45";
            var rUpperMat = WorkbenchRules.CreateRow(upperMatBom, noExist, hostCardFields);
            rUpperMat.SetMaterial("Q235-B");
            HashSet<string> owUpper;
            var wUpper = WorkbenchRules.CollectPropWrites(rUpperMat, userFields, false, hostCardFields, true, out owUpper);
            Check(wUpper.Any(kv => kv.Key == "MATERIAL" && kv.Value == "Q235-B") && owUpper.Contains("MATERIAL"),
                "part with uppercase Custom MATERIAL syncs MATERIAL key on material edit");
            rUpperMat.SetMaterial("");
            var wUpperClear = WorkbenchRules.CollectPropWrites(rUpperMat, userFields, false, hostCardFields, true, out owUpper);
            Check(wUpperClear.Any(kv => kv.Key == "MATERIAL" && kv.Value == "") && owUpper.Contains("MATERIAL"),
                "clearing material also clears uppercase Custom MATERIAL key to prevent resurrection");

            // 8e. LockReason 不得把「非标准件」目录或文件名含「标准件」的定制件误锁，标准件库目录仍保持锁定
            Check(WorkbenchRules.LockReason(@"D:\项目\非标准件\支架.par", false) == "",
                "LockReason must not lock 非标准件 folder");
            Check(WorkbenchRules.LockReason(@"D:\项目\非标准件加工\阀片.par", false) == "",
                "LockReason must not lock 非标准件加工 folder");
            Check(WorkbenchRules.LockReason(@"D:\项目\定制件\标准件改造垫块.par", false) == "",
                "LockReason must not lock custom part whose filename contains 标准件");
            Check(WorkbenchRules.LockReason(@"D:\公司库\标准件\GB70_M8.par", false).Length > 0,
                "LockReason locks 标准件 library directory");
            Check(WorkbenchRules.LockReason(@"D:\公司库\标准件库\GB70_M8.par", false).Length > 0,
                "LockReason locks 标准件库 directory");
            Check(WorkbenchRules.LockReason(@"C:\Standard Parts\M8.par", false).Length > 0,
                "LockReason locks Standard Parts directory");

            // 8f. 零件具备 MechanicalModeling 材料槽位但槽位为空，仅 Custom["材料"]/"Material" 有值（如 Q235-B）：
            //     BaselineMaterial/Prop.Material 必须保持 ""，表格显示 Q235-B 且标为 IsMaterialUnsynced=true；
            //     点「写入属性」或重填 Q235-B 都能真正写入 MechanicalModeling；而无槽位旧模板（GB 公制装配.asm）则保持已同步。
            var mmEmptyCustomMatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\mm_empty_custom_mat.par",
                DrawingNo = "mm_empty_custom_mat", PartName = "垫板",
                Material = "Q235-B", BaselineMaterial = "", BaselineMaterialLoaded = true,
                HasMechanicalMaterialSlot = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            mmEmptyCustomMatBom.RawCustomProps["零件名"] = "垫板";
            mmEmptyCustomMatBom.RawCustomProps["图号"] = "mm_empty_custom_mat";
            mmEmptyCustomMatBom.RawCustomProps["数量"] = "1";
            mmEmptyCustomMatBom.RawCustomProps["批次"] = "第一批";
            mmEmptyCustomMatBom.RawCustomProps["优先等级"] = "A";
            mmEmptyCustomMatBom.RawCustomProps["材料"] = "Q235-B";
            var rMmEmpty = WorkbenchRules.CreateRow(mmEmptyCustomMatBom, noExist, hostCardFields);
            Check(rMmEmpty.Prop.Material == "" && rMmEmpty.Bom.Material == "Q235-B" && !rMmEmpty.PropDirty,
                "empty MM + Custom 材料 keeps Prop.Material='' while displaying Q235-B without false PropDirty");
            Check(WorkbenchRules.IsMaterialUnsynced(rMmEmpty) && WorkbenchRules.HasUnsyncedCoreProps(rMmEmpty, userFields, hostCardFields),
                "empty MM + Custom 材料 flags IsMaterialUnsynced=true");
            Check(WorkbenchRules.TryCollectMaterialWrite(rMmEmpty, true, out matWrite) && matWrite == "Q235-B",
                "TryCollectMaterialWrite schedules Q235-B for empty MM + Custom 材料");
            // 外部刷新（仍为空 MM + Custom["材料"]=Q235-B）绝不能把 Prop.Material 误覆盖成 Q235-B
            Check(!rMmEmpty.MergeExternalProps(mmEmptyCustomMatBom.RawCustomProps, "", true, "", "")
                && rMmEmpty.Prop.Material == "" && WorkbenchRules.IsMaterialUnsynced(rMmEmpty),
                "MergeExternalProps with hasMechanicalMaterialSlot=true keeps Prop.Material='' and IsMaterialUnsynced=true");
            // 重填相同名称 Q235-B 也必须标脏 MaterialEdited=true
            rMmEmpty.SetMaterial("Q235-B");
            Check(rMmEmpty.IsMaterialEdited && rMmEmpty.PropDirty && WorkbenchRules.TryCollectMaterialWrite(rMmEmpty, false, out matWrite) && matWrite == "Q235-B",
                "re-entering Q235-B when MM is empty marks MaterialEdited=true");
            // 撤销修改后回到初始显示 Q235-B（而非把 Custom 回退清空）且仍保持未同步提示
            rMmEmpty.RevertAllEdits();
            Check(!rMmEmpty.IsMaterialEdited && rMmEmpty.Prop.Material == "" && rMmEmpty.Bom.Material == "Q235-B" && WorkbenchRules.IsMaterialUnsynced(rMmEmpty),
                "RevertAllEdits preserves Custom fallback display Q235-B while keeping Prop.Material=''");
            // 显式清空空 MM + 非空 Custom["材料"] 行：必须标脏并同步清空 Custom["材料"]，外部未清空前刷新不得吞掉待写清空
            rMmEmpty.SetMaterial("");
            HashSet<string> owMmClear;
            var wMmClear = WorkbenchRules.CollectPropWrites(rMmEmpty, userFields, false, hostCardFields, true, out owMmClear);
            Check(rMmEmpty.IsMaterialEdited && rMmEmpty.PropDirty && WorkbenchRules.TryCollectMaterialWrite(rMmEmpty, false, out matWrite) && matWrite == "",
                "clearing empty-MM + Custom 材料 marks MaterialEdited=true and schedules empty material write");
            Check(wMmClear.Any(kv => kv.Key == "材料" && kv.Value == "") && owMmClear.Contains("材料"),
                "clearing empty-MM + Custom 材料 schedules Custom 材料='' overwrite to prevent resurrection");
            Check(!rMmEmpty.MergeExternalProps(mmEmptyCustomMatBom.RawCustomProps, "", true, "", "")
                && rMmEmpty.IsMaterialEdited && rMmEmpty.Bom.Material == "",
                "MergeExternalProps preserves pending material clear while Custom 材料 is still non-empty in CAD");
            var clearedCustomMap = new Dictionary<string, string>(mmEmptyCustomMatBom.RawCustomProps, StringComparer.OrdinalIgnoreCase);
            clearedCustomMap["材料"] = "";
            Check(rMmEmpty.MergeExternalProps(clearedCustomMap, "", true, "", "")
                && !rMmEmpty.IsMaterialEdited && !rMmEmpty.PropDirty && rMmEmpty.Bom.Material == "",
                "MergeExternalProps clears MaterialEdited once both MM and Custom 材料 are cleared in CAD");
            // 外部修改或清空 Custom["材料"]（MM 仍为空）时同步更新展示材料；但记忆覆写（Bom.Material != oldDisplayMat）保持不被吞掉
            var extChangedCustom = new Dictionary<string, string>(mmEmptyCustomMatBom.RawCustomProps, StringComparer.OrdinalIgnoreCase);
            extChangedCustom["材料"] = "45#";
            Check(rMmEmpty.MergeExternalProps(extChangedCustom, "", true, "", "")
                && rMmEmpty.Prop.Material == "" && rMmEmpty.Bom.Material == "45#" && WorkbenchRules.IsMaterialUnsynced(rMmEmpty),
                "MergeExternalProps updates fallback display material when external Custom 材料 changes");
            extChangedCustom["材料"] = "Q235-B";
            Check(rMmEmpty.MergeExternalProps(extChangedCustom, "", true, "", "")
                && rMmEmpty.Bom.Material == "Q235-B" && rMmEmpty.Prop.Material == "",
                "MergeExternalProps tracks subsequent external Custom 材料 change");
            Check(rMmEmpty.MergeExternalProps(clearedCustomMap, "", true, "", "")
                && rMmEmpty.Bom.Material == "" && !WorkbenchRules.IsMaterialUnsynced(rMmEmpty),
                "MergeExternalProps clears fallback display material when external Custom 材料 is cleared");
            // 恢复回 Q235-B 后再验证记忆覆写保护
            rMmEmpty.MergeExternalProps(mmEmptyCustomMatBom.RawCustomProps, "", true, "", "");
            rMmEmpty.Bom.Material = "6063-T5"; // 模拟装配记忆覆写（MaterialEdited=false）
            Check(!rMmEmpty.MergeExternalProps(mmEmptyCustomMatBom.RawCustomProps, "", true, "", "")
                && rMmEmpty.Bom.Material == "6063-T5" && WorkbenchRules.IsMaterialUnsynced(rMmEmpty),
                "MergeExternalProps preserves memory-restored material override when CAD MM and Custom are unchanged");
            rMmEmpty.Bom.Material = "Q235-B";
            // 外部 CAD 真正写入 Q235-B 到 MechanicalModeling 后刷新自动消未同步
            Check(rMmEmpty.MergeExternalProps(mmEmptyCustomMatBom.RawCustomProps, "Q235-B", true, "", "")
                && rMmEmpty.Prop.Material == "Q235-B" && !WorkbenchRules.IsMaterialUnsynced(rMmEmpty),
                "MergeExternalProps clears IsMaterialUnsynced once MM receives Q235-B");

            // 对比：真正缺少 MechanicalModeling 材料槽位的模板（GB 公制装配.asm）以 Custom["材料"] 为权威材料，已同步且不误报未同步
            var noMmSlotBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\gb_asm.asm",
                DrawingNo = "gb_asm", PartName = "公制总装",
                Material = "Q235-B", BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                HasMechanicalMaterialSlot = false,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            noMmSlotBom.RawCustomProps["零件名"] = "公制总装";
            noMmSlotBom.RawCustomProps["图号"] = "gb_asm";
            noMmSlotBom.RawCustomProps["数量"] = "1";
            noMmSlotBom.RawCustomProps["批次"] = "第一批";
            noMmSlotBom.RawCustomProps["优先等级"] = "A";
            noMmSlotBom.RawCustomProps["材料"] = "Q235-B";
            var rNoMmSlot = WorkbenchRules.CreateRow(noMmSlotBom, noExist, hostCardFields);
            Check(!WorkbenchRules.IsMaterialUnsynced(rNoMmSlot) && !WorkbenchRules.TryCollectMaterialWrite(rNoMmSlot, true, out matWrite),
                "template without MM slot treats Custom 材料 as authoritative and synced");
            Check(!rNoMmSlot.MergeExternalProps(noMmSlotBom.RawCustomProps, "", false, "", "")
                && rNoMmSlot.Prop.Material == "Q235-B" && !WorkbenchRules.IsMaterialUnsynced(rNoMmSlot),
                "MergeExternalProps with hasMechanicalMaterialSlot=false keeps Custom 材料 authoritative");

            // 8g. LoadMetrics / 外部重读恢复读取失败行（ReadProblem -> ""）并同步 Prop / BaselineMaterial，且不破坏待写清空材料
            var errBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\recover_part.par",
                DrawingNo = "recover_part", PartName = "recover_part",
                Material = "", BaselineMaterial = "", BaselineMaterialLoaded = true,
                ReadProblem = "读属性失败：共享违例",
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            var rErr = WorkbenchRules.CreateRow(errBom, noExist, hostCardFields);
            Check(!rErr.CanWriteProps && rErr.Prop.Problem.Length > 0, "errored row starts with CanWriteProps=false");
            var recoveredCustom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "零件名", "支撑块" },
                { "图号", "recover_part" },
                { "数量", "1" },
                { "批次", "第一批" },
                { "优先等级", "A" }
            };
            Check(rErr.MergeExternalProps(recoveredCustom, "Q235-B", true, "苏英治", ""),
                "MergeExternalProps recovers errored row after metrics open");
            Check(rErr.CanWriteProps && rErr.Prop.Problem == "" && rErr.Bom.ReadProblem == "",
                "recovered row clears both Prop.Problem and Bom.ReadProblem and restores CanWriteProps=true");
            Check(rErr.Prop.Original.ContainsKey("零件名") && rErr.Prop.Material == "Q235-B"
                && rErr.Bom.Material == "Q235-B" && rErr.Bom.BaselineMaterial == "Q235-B"
                && !WorkbenchRules.IsMaterialUnsynced(rErr),
                "recovered row syncs Prop.Original, Prop.Material, Bom.Material, BaselineMaterial without false unsynced state");
            // 若用户已主动清空材料（MaterialEdited=true，Bom.Material=""），读取尺寸补读属性时不得把待写清空覆盖回原 CAD 材料
            rErr.SetMaterial("");
            Check(rErr.IsMaterialEdited && rErr.Bom.Material == "", "user cleared material pending write");
            Check(!rErr.MergeExternalProps(recoveredCustom, "Q235-B", true, "苏英治", "")
                && rErr.IsMaterialEdited && rErr.Bom.Material == "" && rErr.Prop.Material == "Q235-B",
                "MergeExternalProps during metrics load preserves user pending material clear");
        }

        static void TestWorkbenchSortFilterAndUndo() {
            // 1. 自然排序：2 排在 10 前面，忽略大小写
            Check(WorkbenchRules.NaturalCompare("SK26.01-SD-15-2", "SK26.01-SD-15-10") < 0, "natural compare: 2 < 10");
            Check(WorkbenchRules.NaturalCompare("SK26.01-SD-15-10", "SK26.01-SD-15-2") > 0, "natural compare: 10 > 2");
            Check(WorkbenchRules.NaturalCompare("part02", "PART10") < 0, "natural compare case-insensitive");
            Check(WorkbenchRules.NaturalCompare("A-2", "A-02") < 0, "natural compare shorter numeric tie-breaker");

            Func<string, bool> noExist = p => false;
            var r1 = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\SK-10.par", PartName = "底座", DrawingNo = "SK-10", Material = "Q235-B", Quantity = 10, Category = 4, Selected = true }, noExist);
            var r2 = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\SK-2.par", PartName = "支架", DrawingNo = "SK-2", Material = "", Quantity = 2, Category = 2, Selected = true }, noExist);
            var r3 = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\SK-1.asm", PartName = "总成", DrawingNo = "SK-1", Material = "SUS304", Quantity = 1, Category = 1, Selected = false }, noExist);
            var r4 = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\SK-3.par", PartName = "压板", DrawingNo = "SK-3", Material = "Q235-B", Quantity = 4, Category = 4, Selected = true }, noExist);

            // 2. 排序：文件名自然升序/降序、数量数值升序/降序、文本空白无论升降序均置底、勾选列升序已勾选在前
            var rows = new List<WorkbenchRow> { r1, r2, r3, r4 };
            WorkbenchRules.SortRows(rows, "col:old", 1, r => "");
            Check(rows[0] == r3 && rows[1] == r2 && rows[2] == r4 && rows[3] == r1, "natural sort asc on col:old: SK-1, SK-2, SK-3, SK-10");
            WorkbenchRules.SortRows(rows, "col:old", -1, r => "");
            Check(rows[0] == r1 && rows[1] == r4 && rows[2] == r2 && rows[3] == r3, "natural sort desc on col:old: SK-10, SK-3, SK-2, SK-1");

            WorkbenchRules.SortRows(rows, "prop:数量", 1, r => "");
            Check(rows[0].Bom.Quantity == 1 && rows[1].Bom.Quantity == 2 && rows[2].Bom.Quantity == 4 && rows[3].Bom.Quantity == 10, "numeric sort asc on prop:数量");
            WorkbenchRules.SortRows(rows, "prop:数量", -1, r => "");
            Check(rows[0].Bom.Quantity == 10 && rows[3].Bom.Quantity == 1, "numeric sort desc on prop:数量");

            WorkbenchRules.SortRows(rows, "col:mat", 1, r => "");
            Check(rows[3] == r2, "blank material stays last on asc sort");
            WorkbenchRules.SortRows(rows, "col:mat", -1, r => "");
            Check(rows[3] == r2 && rows[0] == r3, "blank material ALSO stays last on desc sort (Excel behavior)");

            WorkbenchRules.SortRows(rows, "col:sel", 1, r => "");
            Check(rows[0].Bom.Selected && rows[1].Bom.Selected && rows[2].Bom.Selected && !rows[3].Bom.Selected, "col:sel asc puts selected rows first");

            // 3. 唯一值统计（(空白) 置顶 + 计数准确）与多列级联筛选
            var distinctMat = WorkbenchRules.DistinctColumnValues(rows, "col:mat", r => "");
            Check(distinctMat.Count == 3 && distinctMat[0].Key == WorkbenchRules.BlankToken && distinctMat[0].Value == 1, "DistinctColumnValues puts (空白) first with count 1");
            Check(distinctMat.Any(kv => kv.Key == "Q235-B" && kv.Value == 2), "DistinctColumnValues counts Q235-B == 2");

            var filters = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal) {
                { "col:mat", new HashSet<string>(new[] { "Q235-B" }, StringComparer.Ordinal) },
                { "col:kind", new HashSet<string>(new[] { "零件" }, StringComparer.Ordinal) }
            };
            Check(WorkbenchRules.PassesColumnFilters(r1, "", filters, null), "r1 passes mat=Q235-B & kind=零件");
            Check(!WorkbenchRules.PassesColumnFilters(r2, "", filters, null), "r2 fails mat=Q235-B");
            Check(!WorkbenchRules.PassesColumnFilters(r3, "", filters, null), "r3 fails both filters");
            // 级联：在打开材料筛选时跳过 col:mat，仍只看到 kind=零件 下的材料（不包含 r3 的 SUS304）
            var matCands = rows.Where(r => WorkbenchRules.PassesColumnFilters(r, "", filters, "col:mat")).ToList();
            Check(matCands.Count == 3 && !matCands.Contains(r3), "cascading excludeColKey keeps other column filters active");

            // 4. Undo 快照捕获与精确回滚
            var snap = r1.CaptureSnapshot();
            r1.SetPropValue("零件名称", "改错的名字");
            r1.SetMaterial("AL6061");
            r1.Rename.SetNewBase("WRONG-NAME");
            r1.Bom.Selected = false;
            Check(r1.Bom.PartName == "改错的名字" && r1.RenameChanged && r1.PropDirty && !r1.Bom.Selected, "row mutated before undo");
            r1.RestoreSnapshot(snap);
            Check(r1.Bom.PartName == "底座" && r1.Bom.Material == "Q235-B" && !r1.RenameChanged && !r1.PropDirty && r1.Bom.Selected, "RestoreSnapshot restores all editable fields cleanly");

            // 5. 剪贴板 TSV 格式化与解析往返（含特殊换行/制表符清洗）
            var block = new List<IList<string>> {
                new[] { "零件A", "SK-01\t带Tab" },
                new[] { "零件B\r\n换行", "SK-02" }
            };
            string tsv = WorkbenchRules.FormatClipboardBlock(block);
            var parsed = PropCardFields.ParseClipboard(tsv);
            Check(parsed.Count == 2 && parsed[0].Length == 2 && parsed[0][0] == "零件A" && parsed[0][1] == "SK-01 带Tab" && parsed[1][0] == "零件B 换行" && parsed[1][1] == "SK-02",
                "FormatClipboardBlock + ParseClipboard roundtrips cleanly: " + tsv);
        }

        static void TestBlankQuantity() {
            Func<string, bool> noExist = p => false;
            var opt = new BomOptions { IncludeDraft = false, IncludeDwg = false, IncludeJpg = false, IncludePdf = false };

            // 1. 清空数量 -> Blank（非 "0"、不污染 EffectiveTemplateProps、支持 Original["数量"]=="" 与缺失两种初始态）
            var bomWithOrig = new BomItem { ModelPath = @"D:\p\B1.par", PartName = "垫片", DrawingNo = "SK-001", Material = "Q235-B", Quantity = 5, OccCount = 2, Selected = true };
            bomWithOrig.RawCustomProps["数量"] = "5";
            var row1 = WorkbenchRules.CreateRow(bomWithOrig, noExist);
            row1.SetPropValue("数量", "   ");
            Check(row1.Bom.QuantityBlank && row1.Bom.Quantity == 0 && row1.Bom.QuantityInvalid == "", "clearing 数量 sets QuantityBlank=true and Quantity=0");
            Check(row1.GetPropValue("数量") == "", "GetPropValue(数量) returns empty string when blank");
            Check(!row1.EffectiveTemplateProps().ContainsKey("数量"), "EffectiveTemplateProps strips stale Original[数量] when blank");

            var bomEmptyOrig = new BomItem { ModelPath = @"D:\p\B2.par", PartName = "挡板", DrawingNo = "SK-002", Material = "45#", Quantity = 2, OccCount = 2, Selected = true };
            bomEmptyOrig.RawCustomProps["数量"] = "";
            var row2 = WorkbenchRules.CreateRow(bomEmptyOrig, noExist);
            Check(row2.GetPropValue("数量") == "2", "explicit empty Original[数量] falls back to positive OccCount before user clears");
            row2.SetPropValue("数量", "");
            Check(row2.Bom.QuantityBlank && row2.GetPropValue("数量") == "", "explicit empty Original[数量] stays blank after user clears");

            // 锁定行（!CanWriteProps）同样允许在表里清空和输入非法数量并正确回显
            var lockedBom = new BomItem { ModelPath = @"C:\Program Files\NDS\Std\Pin.par", PartName = "销", DrawingNo = "PIN-01", Material = "45#", Quantity = 4, Selected = true };
            var lockedRow = WorkbenchRules.CreateRow(lockedBom, noExist);
            Check(!lockedRow.CanWriteProps, "Program Files row has CanWriteProps=false");
            lockedRow.SetPropValue("数量", "");
            Check(lockedRow.GetPropValue("数量") == "" && lockedRow.Bom.QuantityBlank, "!CanWriteProps blank quantity returns empty");
            lockedRow.SetPropValue("数量", "bad");
            Check(lockedRow.GetPropValue("数量") == "bad" && lockedRow.Bom.QuantityInvalid == "bad", "!CanWriteProps invalid quantity preserves input text");

            // 2. 非法输入校验与恢复正常整数
            row1.SetPropValue("数量", "0");
            Check(!row1.Bom.QuantityBlank && row1.Bom.Quantity == 0 && row1.Bom.QuantityInvalid == "0", "0 marks QuantityInvalid='0'");
            Check(row1.GetPropValue("数量") == "0", "GetPropValue returns invalid input text '0'");
            row1.SetPropValue("数量", "abc");
            Check(!row1.Bom.QuantityBlank && row1.Bom.QuantityInvalid == "abc", "'abc' marks QuantityInvalid='abc'");
            Check(!row1.EffectiveTemplateProps().ContainsKey("数量"), "EffectiveTemplateProps strips invalid 数量");

            // 3. Undo / Redo 快照（有效 <-> 留空 <-> 非法）
            row1.SetPropValue("数量", "12");
            Check(!row1.Bom.QuantityBlank && row1.Bom.Quantity == 12 && row1.Bom.QuantityInvalid == "", "positive int restores valid quantity");
            var snapValid = row1.CaptureSnapshot();
            row1.SetPropValue("数量", "");
            var snapBlank = row1.CaptureSnapshot();
            row1.SetPropValue("数量", "-3");
            var snapInvalid = row1.CaptureSnapshot();
            row1.RestoreSnapshot(snapBlank);
            Check(row1.Bom.QuantityBlank && row1.Bom.QuantityInvalid == "" && row1.GetPropValue("数量") == "", "Undo restores blank quantity state");
            row1.RestoreSnapshot(snapValid);
            Check(!row1.Bom.QuantityBlank && row1.Bom.Quantity == 12 && row1.GetPropValue("数量") == "12", "Undo restores valid quantity state");
            row1.RestoreSnapshot(snapBlank);
            Check(row1.Bom.QuantityBlank && row1.GetPropValue("数量") == "", "Redo restores blank quantity state");
            row1.RestoreSnapshot(snapInvalid);
            Check(!row1.Bom.QuantityBlank && row1.Bom.QuantityInvalid == "-3" && row1.GetPropValue("数量") == "-3", "Redo restores invalid quantity state");

            // SyncBomFromPropOriginal 与 RevertAllEdits 重置留空与非法状态
            row1.SyncBomFromPropOriginal();
            Check(!row1.Bom.QuantityBlank && row1.Bom.QuantityInvalid == "" && row1.Bom.Quantity == 5, "SyncBomFromPropOriginal resets QuantityBlank/QuantityInvalid and restores Original[数量]");
            row1.SetPropValue("数量", "");
            row1.RevertAllEdits();
            Check(!row1.Bom.QuantityBlank && row1.Bom.QuantityInvalid == "" && row1.Bom.Quantity == 5 && row1.GetPropValue("数量") == "5", "RevertAllEdits clears Edited and restores Original[数量]");

            // 4. 排序：空白与非法数量无论升序/降序均置底
            var sA = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\1.par", DrawingNo = "S-1", Quantity = 10, Selected = true }, noExist);
            var sBlank = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\2.par", DrawingNo = "S-2", Quantity = 1, Selected = true }, noExist);
            sBlank.SetPropValue("数量", "");
            var sB = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\3.par", DrawingNo = "S-3", Quantity = 2, Selected = true }, noExist);
            var sInvalid = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\4.par", DrawingNo = "S-4", Quantity = 1, Selected = true }, noExist);
            sInvalid.SetPropValue("数量", "xyz");
            var sC = WorkbenchRules.CreateRow(new BomItem { ModelPath = @"D:\p\5.par", DrawingNo = "S-5", Quantity = 5, Selected = true }, noExist);
            var sortList = new List<WorkbenchRow> { sA, sBlank, sB, sInvalid, sC };
            WorkbenchRules.SortRows(sortList, "prop:数量", 1, r => "");
            Check(sortList[0] == sB && sortList[1] == sC && sortList[2] == sA && sortList[3] == sBlank && sortList[4] == sInvalid, "prop:数量 asc sorts 2,5,10 then blank/invalid at bottom");
            WorkbenchRules.SortRows(sortList, "prop:数量", -1, r => "");
            Check(sortList[0] == sA && sortList[1] == sC && sortList[2] == sB && sortList[3] == sBlank && sortList[4] == sInvalid, "prop:数量 desc sorts 10,5,2 then blank/invalid at bottom");
            var distinctQty = WorkbenchRules.DistinctColumnValues(sortList, "prop:数量", r => "");
            Check(distinctQty.Count > 0 && distinctQty[0].Key == WorkbenchRules.BlankToken && distinctQty[0].Value == 1, "DistinctColumnValues includes blank quantity as (空白)");

            // 5. 校验：留空通过（0阻塞 0警告），非法字符串 / 非正非留空阻塞
            var blankBom = new BomItem { Selected = true, PartName = "底板", DrawingNo = "SK-100", Material = "Q235-B", Quantity = 0, QuantityBlank = true, Category = 4 };
            var blankIssues = BomRules.Validate(new List<BomItem> { blankBom }, opt);
            Check(blankIssues.Count == 0, "QuantityBlank=true passes validation with 0 blocking and 0 warning issues");

            var invalidBom = new BomItem { Selected = true, PartName = "底板", DrawingNo = "SK-101", Material = "Q235-B", Quantity = 0, QuantityBlank = false, QuantityInvalid = "abc", Category = 4 };
            var invIssues = BomRules.Validate(new List<BomItem> { invalidBom }, opt);
            Check(invIssues.Any(i => i.Blocking && i.Message.Contains("数量「abc」无效")), "QuantityInvalid blocks export with expected message");

            var zeroBom = new BomItem { Selected = true, PartName = "底板", DrawingNo = "SK-102", Material = "Q235-B", Quantity = 0, QuantityBlank = false, Category = 4 };
            var zeroIssues = BomRules.Validate(new List<BomItem> { zeroBom }, opt);
            Check(zeroIssues.Any(i => i.Blocking && i.Message.Contains("数量必须大于 0")), "non-blank Quantity<=0 blocks export with expected message");

            // 6. Excel 导出：留空数量写出空 E 单元格（无 <v> 节点，绝不写成 1）
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-bom-blankqty-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string outFile = Path.Combine(tmpDir, "blank_qty.xlsx");
                var items = new List<BomItem> {
                    new BomItem { PartName = "正常件", DrawingNo = "SK-201", Material = "45#", Quantity = 10, Category = 4 },
                    new BomItem { PartName = "留空件", DrawingNo = "SK-202", Material = "Q235-B", Quantity = 0, QuantityBlank = true, Category = 4 }
                };
                BomXlsxWriter.WriteProcessingList(outFile, new BomHeader { ProjectCode = "SK26.01" }, items, new BomOptions());
                using (var z = ZipFile.OpenRead(outFile)) {
                    string sheetXml = ReadEntry(z, "xl/worksheets/sheet1.xml");
                    var doc = new System.Xml.XmlDocument();
                    doc.LoadXml(sheetXml);
                    var nsm = new System.Xml.XmlNamespaceManager(doc.NameTable);
                    nsm.AddNamespace("m", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                    var e5 = doc.SelectSingleNode("//m:c[@r='E5']/m:v", nsm);
                    var e6Cell = doc.SelectSingleNode("//m:c[@r='E6']", nsm);
                    var e6Val = doc.SelectSingleNode("//m:c[@r='E6']/m:v", nsm);
                    Check(e5 != null && e5.InnerText == "10", "Excel E5 writes 10 for normal item");
                    Check(e6Cell != null && e6Val == null, "Excel E6 writes empty cell without <v> when QuantityBlank=true");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestWindowBoundsAndUxRules() {
            // 1. 窗口位置/尺寸格式化与解析
            var b = new SavedWindowBounds { X = 1950, Y = 80, W = 1400, H = 820, Maximized = true };
            string encoded = WindowBoundsRules.Format(b);
            SavedWindowBounds back;
            Check(WindowBoundsRules.TryParse(encoded, out back) && back.X == 1950 && back.Y == 80 && back.W == 1400 && back.H == 820 && back.Maximized,
                "WindowBoundsRules Format/TryParse roundtrip");
            SavedWindowBounds bad;
            Check(!WindowBoundsRules.TryParse("10,10,50,50,0", out bad), "WindowBoundsRules rejects tiny bounds");
            Check(!WindowBoundsRules.TryParse("broken", out bad), "WindowBoundsRules rejects malformed text");

            // 2. 多屏适配：副屏仍在 -> 保留副屏位置；拔掉副屏 -> 自动拉回主屏居中且不超工作区
            var primary = new RectI(0, 0, 1920, 1040);
            var secondary = new RectI(1920, 0, 1920, 1040);
            var onSec = WindowBoundsRules.FitToScreens(new RectI(2000, 60, 1400, 820), new[] { primary, secondary }, primary, 860, 500);
            Check(onSec.X == 2000 && onSec.Y == 60 && onSec.W == 1400 && onSec.H == 820, "FitToScreens preserves valid secondary monitor placement");

            var unplugged = WindowBoundsRules.FitToScreens(new RectI(2200, 60, 1400, 820), new[] { primary }, primary, 860, 500);
            Check(unplugged.X >= 0 && unplugged.Right <= primary.Right && unplugged.Y >= 0 && unplugged.Bottom <= primary.Bottom,
                "FitToScreens rescues unplugged monitor window onto primary work area");

            var topOff = WindowBoundsRules.FitToScreens(new RectI(100, -10, 1000, 700), new[] { primary }, primary, 600, 400);
            Check(topOff.Y >= 0, "FitToScreens clamps negative top edge back onto screen");

            // 3. 列宽记忆往返与过滤异常项
            var wMap = new Dictionary<string, int>(StringComparer.Ordinal) { { "col:old", 220 }, { "prop:零件名称", 180 }, { "bad:tiny", 5 } };
            string wText = WindowBoundsRules.FormatWidths(wMap);
            var wBack = WindowBoundsRules.ParseWidths(wText);
            Check(wBack.Count == 2 && wBack["col:old"] == 220 && wBack["prop:零件名称"] == 180, "FormatWidths/ParseWidths roundtrip");

            // 4. 文本批量替换纯逻辑
            bool ch;
            string rCi = WindowBoundsRules.ReplaceInText("SK26-a-A", "a", "B", false, out ch);
            Check(ch && rCi == "SK26-B-B", "ReplaceInText case-insensitive");
            string rCs = WindowBoundsRules.ReplaceInText("SK26-a-A", "a", "B", true, out ch);
            Check(ch && rCs == "SK26-B-A", "ReplaceInText case-sensitive");
            string rNone = WindowBoundsRules.ReplaceInText("SK26-01", "ZZ", "YY", false, out ch);
            Check(!ch && rNone == "SK26-01", "ReplaceInText reports unchanged when not found");

            // 5. 自动补全候选合并去重（保留预设在前 + 表内新值追加在后）
            var sug = WorkbenchRules.BuildSuggestions(new[] { "45#", "Q235-B" }, new[] { "q235-b", "AL6061-T6", "", "45#" });
            Check(sug.Length == 3 && sug[0] == "45#" && sug[1] == "Q235-B" && sug[2] == "AL6061-T6", "BuildSuggestions deduplicates preserving preset order");
        }

        static void TestCodeRequestXlsxAndDictionaries() {
            List<string> mats, surfs;
            BomXlsxWriter.ReadErpDictionaries("", out mats, out surfs);
            Check(mats.Count > 100 && mats.Contains("Q235-B"), "ERP material dictionary loaded (" + mats.Count + ")");
            Check(surfs.Count > 100 && surfs.Contains("哑光喷塑RAL9003"), "ERP surface dictionary loaded (" + surfs.Count + ")");

            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-bom-code-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                var items = new List<BomItem> {
                    new BomItem { PartName = "缓存按钮盒支架", DrawingNo = "SK26.01-SD-15-009", Material = "Q235-B", SurfaceTreatment = "哑光喷塑RAL9003", Category = 2 },
                    new BomItem { PartName = "导向块", DrawingNo = "SK26.01-SD-15-099", Material = "POM", SurfaceTreatment = "", Category = 7 }
                };
                string outFile = Path.Combine(tmpDir, "编码申请-加工件.xlsx");
                BomXlsxWriter.WriteCodeRequest(outFile, items, "");
                Check(File.Exists(outFile) && new FileInfo(outFile).Length > 30000, "code request xlsx written");

                using (var z = ZipFile.OpenRead(outFile)) {
                    Check(z.GetEntry("xl/worksheets/sheet3.xml") != null, "material lookup sheet preserved");
                    Check(z.GetEntry("xl/worksheets/sheet4.xml") != null, "surface lookup sheet preserved");
                    Check(z.GetEntry("xl/worksheets/sheet5.xml") != null, "8-category lookup sheet preserved");
                    string s1 = ReadEntry(z, "xl/worksheets/sheet1.xml");
                    string sst = ReadEntry(z, "xl/sharedStrings.xml");
                    Check(s1.Contains("VLOOKUP(TRIM(AG5),材料!$E:$J,6,FALSE)"), "AF5 material VLOOKUP formula");
                    Check(s1.Contains("<v>CL001</v>"), "AF5 cached material code CL001");
                    Check(s1.Contains("VLOOKUP(TRIM(AI5),处理方式!$E:$J,6,FALSE)"), "AH5 surface VLOOKUP formula");
                    Check(s1.Contains("<v>CLFS202</v>"), "AH5 cached surface code CLFS202");
                    Check(s1.Contains("VLOOKUP(AK5,八大类!$A:$B,2,FALSE)"), "AJ5 category VLOOKUP formula");
                    Check(sst.Contains("焊接小件") && sst.Contains("非金属件") && sst.Contains("SK26.01-SD-15-009"), "sharedStrings populated for code request");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestCodeRequestSelection() {
            var a = new BomItem { Selected = true, IncludeInCodeRequest = true, PartName = "新加工件", DrawingNo = "SK26.01-C10-001", Material = "Q235-B", Quantity = 2, Category = 4 };
            var b = new BomItem { Selected = true, IncludeInCodeRequest = false, PartName = "库内公司标准件", DrawingNo = "SK-STD-008", Material = "45#", Quantity = 4, Category = 4, Code = "JF00001234" };
            var c = new BomItem { Selected = false, IncludeInCodeRequest = true, PartName = "未选导出零件", DrawingNo = "SK26.01-C10-003", Material = "45#", Quantity = 1, Category = 4 };

            var all = new List<BomItem> { a, b, c };
            var filtered = BomRules.FilterCodeRequestItems(all);
            Check(filtered.Count == 1 && filtered[0] == a, "FilterCodeRequestItems keeps only Selected && IncludeInCodeRequest");

            // 全部排除出编码申请时 Validate 给非阻塞提示
            var warnOpt = new BomOptions { IncludeCodeRequest = true };
            var onlyExcluded = new List<BomItem> { b };
            var warnIssues = BomRules.Validate(onlyExcluded, warnOpt);
            Check(warnIssues.Any(x => !x.Blocking && x.Message.Contains("编码申请")),
                "Validate emits non-blocking warning when IncludeCodeRequest=true but no items checked for code request");

            // 验证写出《编码申请-加工件.xlsx》只包含筛选后的 1 个零件，不含库内标准件 SK-STD-008
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-bom-codereq-sel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string outFile = Path.Combine(tmpDir, "编码申请-加工件.xlsx");
                BomXlsxWriter.WriteCodeRequest(outFile, filtered, "");
                using (var z = ZipFile.OpenRead(outFile)) {
                    string sst = ReadEntry(z, "xl/sharedStrings.xml");
                    Check(sst.Contains("SK26.01-C10-001") && sst.Contains("新加工件"), "code request includes checked item");
                    Check(!sst.Contains("SK-STD-008") && !sst.Contains("库内公司标准件"), "code request excludes unchecked company standard part");
                }
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestSourceMemoryStore() {
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-bom-mem-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string storePath = Path.Combine(tmpDir, "quickbom-memory.tsv");
                string asmA = @"D:\桌面\SK26.01\机器人线缆型材架子\线缆架子.asm";
                string asmB = @"D:\桌面\SK26.01\另一机构\底座.asm";

                var hA = new BomHeader {
                    Customer = "丰田雷克萨斯",
                    ProjectCode = "SK26.01",
                    ProjectName = "金山PACK线",
                    LineNo = "L2",
                    StationNo = "C10",
                    SequenceNo = "03",
                    MechanismNo = "SK26.01-XC-01",
                    ListTitle = "线缆架子",
                    EngineerRegion = "上海",
                    EngineerName = "苏英治",
                    IssueDate = new DateTime(2026, 12, 10),
                    DeliveryDate = new DateTime(2026, 12, 25)
                };
                var item1 = new BomItem {
                    ModelPath = @"D:\桌面\SK26.01\机器人线缆型材架子\SK26.01-XC-01-001.par",
                    Selected = true, IncludeInCodeRequest = true, Category = 8, CategoryManual = true,
                    Material = "6063-T5", BaselineMaterial = "",
                    Quantity = 6, OccCount = 2,
                    ChangeReason = "设变", BaselineChangeReason = "正常设计",
                    Remark = "加急", BaselineRemark = "",
                    Code = "JF99001", BaselineCode = "",
                    LookupDrawingNo = "LD-01", LookupPartName = "LN-01", TagCode = "TAG-01"
                };
                var item2 = new BomItem {
                    ModelPath = @"D:\桌面\SK26.01\机器人线缆型材架子\SK-STD-008.par",
                    Selected = true, IncludeInCodeRequest = false, Category = 4,
                    Material = "45#", BaselineMaterial = "45#",
                    Quantity = 0, QuantityBlank = true, OccCount = 4
                };
                var item3 = new BomItem {
                    ModelPath = @"D:\桌面\SK26.01\机器人线缆型材架子\辅助件.par",
                    Selected = false, IncludeInCodeRequest = false, Category = 4,
                    Material = "Q235-B", BaselineMaterial = "Q235-B"
                };

                var capA = BomMemoryStore.Capture(asmA, hA, true, @"D:\交付\线缆架子", @"D:\交付\线缆架子\SK26.01-C10-03-加工件清单（线缆架子）-苏英治-20261210", false, new[] { item1, item2, item3 });
                BomMemoryStore.Save(storePath, capA);

                var hB = new BomHeader { Customer = "其他客户", ProjectCode = "SK99.01", StationNo = "A01", ListTitle = "底座", EngineerName = "张三", DeliveryDate = new DateTime(2027, 1, 5) };
                var capB = BomMemoryStore.Capture(asmB, hB, false, "", @"E:\手工目录", true, new List<BomItem>());
                BomMemoryStore.Save(storePath, capB);

                // 重新载入装配 A：表头、交期、自定义下发日、输出父目录与全部行状态均精确恢复
                var loadedA = BomMemoryStore.Load(storePath, asmA);
                Check(loadedA != null, "BomMemoryStore loads saved assembly A");
                var restoredHeader = new BomHeader { ProjectCode = "DEFAULT", ListTitle = "线缆架子总装配" };
                bool customIssue; string outBase, outFolder; bool outManual;
                BomMemoryStore.ApplyHeader(loadedA, restoredHeader, out customIssue, out outBase, out outFolder, out outManual);
                Check(restoredHeader.Customer == "丰田雷克萨斯" && restoredHeader.ProjectCode == "SK26.01" && restoredHeader.ProjectName == "金山PACK线"
                    && restoredHeader.LineNo == "L2" && restoredHeader.StationNo == "C10" && restoredHeader.SequenceNo == "03"
                    && restoredHeader.MechanismNo == "SK26.01-XC-01" && restoredHeader.ListTitle == "线缆架子"
                    && restoredHeader.EngineerName == "苏英治" && restoredHeader.DeliveryDate == new DateTime(2026, 12, 25)
                    && customIssue && restoredHeader.IssueDate == new DateTime(2026, 12, 10),
                    "ApplyHeader restores all remembered fields for assembly A");
                Check(outBase == @"D:\交付\线缆架子" && !outManual, "ApplyHeader restores outputBaseDir and keeps standard auto-naming");

                // 恢复行状态：item1 CAD材料未变 -> 恢复手动材料/八大类/数量/变更/备注/编码；item2 CAD材料被用户在天工里改成 SUS304 -> 新CAD材料优先，但仍恢复不申编码与数量留空
                var fresh1 = new BomItem { ModelPath = item1.ModelPath, Selected = false, IncludeInCodeRequest = false, Material = "", BaselineMaterial = "", OccCount = 2, Quantity = 2 };
                var fresh2 = new BomItem { ModelPath = item2.ModelPath, Selected = true, IncludeInCodeRequest = true, Material = "SUS304", BaselineMaterial = "SUS304", OccCount = 4, Quantity = 4 };
                var fresh3 = new BomItem { ModelPath = item3.ModelPath, Selected = true, IncludeInCodeRequest = true, Material = "Q235-B", BaselineMaterial = "Q235-B" };
                int hit = BomMemoryStore.ApplyRows(loadedA, new[] { fresh1, fresh2, fresh3 });
                Check(hit == 3, "ApplyRows matched all 3 rows");
                Check(fresh1.Selected && fresh1.IncludeInCodeRequest && fresh1.Category == 8 && fresh1.CategoryManual
                    && fresh1.Material == "6063-T5" && fresh1.Quantity == 6 && fresh1.ChangeReason == "设变"
                    && fresh1.Remark == "加急" && fresh1.Code == "JF99001" && fresh1.LookupDrawingNo == "LD-01"
                    && fresh1.LookupPartName == "LN-01" && fresh1.TagCode == "TAG-01",
                    "ApplyRows restores item1 edited BOM fields");
                Check(fresh2.Selected && !fresh2.IncludeInCodeRequest && fresh2.QuantityBlank && fresh2.Material == "SUS304",
                    "ApplyRows preserves fresh CAD material SUS304 while restoring IncludeInCodeRequest=false and QuantityBlank=true");
                Check(!fresh3.Selected && !fresh3.IncludeInCodeRequest, "ApplyRows restores unchecked Selected=false");

                // 当文件有空 MM 槽位 + Custom["材料"]="Q235-B"（BaselineMaterial=""，Material="Q235-B"）时，
                // ApplyRows 按真实 CAD 基线（BaselineMaterial=""）比对，仍能恢复上次表格手动改过的材料 "6063-T5"
                var freshMmEmptyCustom = new BomItem {
                    ModelPath = item1.ModelPath, Selected = true,
                    Material = "Q235-B", BaselineMaterial = "", BaselineMaterialLoaded = true,
                    HasMechanicalMaterialSlot = true, OccCount = 2, Quantity = 2
                };
                BomMemoryStore.ApplyRows(loadedA, new[] { freshMmEmptyCustom });
                Check(freshMmEmptyCustom.Material == "6063-T5" && freshMmEmptyCustom.BaselineMaterial == "",
                    "ApplyRows compares against BaselineMaterial when BaselineMaterialLoaded=true");

                // 装配 B 相互独立，且支持手填完整输出目录恢复
                var loadedB = BomMemoryStore.Load(storePath, asmB);
                Check(loadedB != null, "BomMemoryStore keeps assembly B isolated");
                var restoredB = new BomHeader();
                BomMemoryStore.ApplyHeader(loadedB, restoredB, out customIssue, out outBase, out outFolder, out outManual);
                Check(restoredB.ListTitle == "底座" && !customIssue && restoredB.IssueDate == DateTime.Today
                    && outManual && outFolder == @"E:\手工目录",
                    "Assembly B restores manual outputFolder and rolls non-custom IssueDate to Today");
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        static void TestStandardAuthorRenameAndCategoryBugs() {
            Func<string, bool> noExist = p => false;
            var hostCardFields = new HashSet<string>(new[] {
                "图号", "零件名", "作者", "数量", "表面处理", "项目名称", "优先等级", "批次", "版本号", "零件八大类"
            }, StringComparer.OrdinalIgnoreCase);
            var userFields = new List<string> {
                "零件名", "作者", "项目名称", "表面处理", "优先等级", "加工优先等级",
                "批次", "版本号1", "数量", "图号", "子装配体图号", "总装配图号"
            };

            // 1. 精确复现「作者写不进工程图，仍显示 admin」：
            //    SummaryInformation["作者"]="admin" + 遗留 Custom["作者"]="苏英治" + 模板空 Custom["设计"]=""
            var legacyAuthBom = new BomItem {
                Selected = true,
                ModelPath = @"D:\proj\SK26.01-L0-OP10-01-100.psm",
                DrawingNo = "SK26.01-L0-OP10-01-100",
                PartName = "电葫芦手柄盒",
                Material = "Q235-B",
                BaselineMaterial = "Q235-B",
                BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            legacyAuthBom.RawStandardProps["作者"] = "admin";
            legacyAuthBom.RawStandardProps["版本号"] = "";
            legacyAuthBom.RawCustomProps["零件名"] = "电葫芦手柄盒";
            legacyAuthBom.RawCustomProps["零件名称"] = "电葫芦手柄盒";
            legacyAuthBom.RawCustomProps["图号"] = "SK26.01-L0-OP10-01-100";
            legacyAuthBom.RawCustomProps["数量"] = "1";
            legacyAuthBom.RawCustomProps["批次"] = "第一批";
            legacyAuthBom.RawCustomProps["优先等级"] = "A";
            legacyAuthBom.RawCustomProps["加工优先等级"] = "A";
            legacyAuthBom.RawCustomProps["作者"] = "苏英治";
            legacyAuthBom.RawCustomProps["设计"] = "";
            legacyAuthBom.RawCustomProps["版本号1"] = "";

            var rAuth = WorkbenchRules.CreateRow(legacyAuthBom, noExist, hostCardFields);
            Check(rAuth.GetPropValue("作者") == "苏英治", "legacy Custom[作者] displays 苏英治 over admin");
            Check(WorkbenchRules.IsFieldUnsynced(rAuth, "作者", userFields, hostCardFields), "legacy Custom[作者] vs SummaryInformation=admin flagged unsynced");
            Check(WorkbenchRules.HasUnsyncedCoreProps(rAuth, userFields, hostCardFields), "HasUnsyncedCoreProps catches unsynced 作者");
            HashSet<string> owAuth;
            var wAuth = WorkbenchRules.CollectPropWrites(rAuth, userFields, true, hostCardFields, true, out owAuth);
            Check(wAuth.Any(kv => kv.Key == "作者" && kv.Value == "苏英治") && owAuth.Contains("作者"), "CollectPropWrites schedules 作者=苏英治 overwrite");
            Check(wAuth.Any(kv => kv.Key == "设计" && kv.Value == "苏英治") && owAuth.Contains("设计"), "CollectPropWrites also syncs 设计=苏英治 for A4-SK图纸.dft");
            rAuth.CommitPropWrites(wAuth);
            Check(!rAuth.PropDirty && !WorkbenchRules.HasUnsyncedCoreProps(rAuth, userFields, hostCardFields), "CommitPropWrites clears unsynced 作者/设计");
            Check(rAuth.Prop.StandardOriginal["作者"] == "苏英治" && rAuth.Bom.RawStandardProps["作者"] == "苏英治" && rAuth.Bom.RawCustomProps["设计"] == "苏英治",
                "CommitPropWrites updates StandardOriginal, RawStandardProps, and RawCustomProps[设计]");

            // 1b. 纯净 SK 模板（SummaryInformation["作者"]="admin"，无 Custom["作者"]，有空 Custom["设计"]）：
            //     默认不误报未同步；编辑 作者 -> 同步写 作者+设计；编辑 设计 -> 同步写 设计+作者；同时显式改两个不同值则分别尊重；版本号 ↔ 版本号1 双向同步
            var cleanAuthBom = new BomItem {
                Selected = true,
                ModelPath = @"D:\proj\SK26.01-L0-OP10-01-101.psm",
                DrawingNo = "SK26.01-L0-OP10-01-101",
                PartName = "盖板",
                Material = "Q235-B", BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 2, OccCount = 2, Batch = "第一批", Priority = "A"
            };
            cleanAuthBom.RawStandardProps["作者"] = "admin";
            cleanAuthBom.RawStandardProps["版本号"] = "";
            cleanAuthBom.RawCustomProps["零件名"] = "盖板";
            cleanAuthBom.RawCustomProps["零件名称"] = "盖板";
            cleanAuthBom.RawCustomProps["图号"] = "SK26.01-L0-OP10-01-101";
            cleanAuthBom.RawCustomProps["数量"] = "2";
            cleanAuthBom.RawCustomProps["批次"] = "第一批";
            cleanAuthBom.RawCustomProps["优先等级"] = "A";
            cleanAuthBom.RawCustomProps["加工优先等级"] = "A";
            cleanAuthBom.RawCustomProps["设计"] = "";
            cleanAuthBom.RawCustomProps["版本号1"] = "";

            var rClean = WorkbenchRules.CreateRow(cleanAuthBom, noExist, hostCardFields);
            Check(!WorkbenchRules.HasUnsyncedCoreProps(rClean, userFields, hostCardFields), "clean SK template with admin author does not false-flag unsynced");
            rClean.SetPropValue("作者", "苏英治");
            rClean.SetPropValue("版本号1", "B");
            HashSet<string> owClean;
            var wClean = WorkbenchRules.CollectPropWrites(rClean, userFields, true, hostCardFields, true, out owClean);
            Check(wClean.Any(kv => kv.Key == "作者" && kv.Value == "苏英治") && owClean.Contains("作者"), "editing 作者 writes 作者");
            Check(wClean.Any(kv => kv.Key == "设计" && kv.Value == "苏英治") && owClean.Contains("设计"), "editing 作者 syncs 设计");
            Check(wClean.Any(kv => kv.Key == "版本号1" && kv.Value == "B") && wClean.Any(kv => kv.Key == "版本号" && kv.Value == "B"),
                "editing 版本号1 syncs standard 版本号");
            rClean.CommitPropWrites(wClean);
            Check(!rClean.Bom.RawCustomProps.ContainsKey("作者"), "clean template CommitPropWrites does not fabricate Custom[作者]");
            Check(rClean.EffectiveTemplateProps().ContainsKey("作者") && rClean.EffectiveTemplateProps()["作者"] == "苏英治",
                "EffectiveTemplateProps exposes StandardOriginal 作者 for rename templates");

            // 编辑 设计 -> 同步 作者；同时编辑两者不同值 -> 分别保留
            rClean.SetPropValue("设计", "王五");
            HashSet<string> owDes;
            var wDes = WorkbenchRules.CollectPropWrites(rClean, PropCardFields.Default, true, hostCardFields, true, out owDes);
            Check(wDes.Any(kv => kv.Key == "设计" && kv.Value == "王五") && wDes.Any(kv => kv.Key == "作者" && kv.Value == "王五"),
                "editing 设计 syncs standard 作者");
            rClean.SetPropValue("作者", "李四");
            var wBoth = WorkbenchRules.CollectPropWrites(rClean, userFields, false, hostCardFields, true, out owDes);
            Check(wBoth.Any(kv => kv.Key == "作者" && kv.Value == "李四") && wBoth.Any(kv => kv.Key == "设计" && kv.Value == "王五"),
                "explicitly editing both 作者 and 设计 preserves each distinct value");

            // 2. 精确复现「批量改名后出清单仍输出老旧名 手柄盒」：
            //    2a. 工作台内改名：Custom["图号"] == oldBase ("手柄盒") -> 改名为 SK26.01-L0-OP10-01-100 后，Bom.DrawingNo 与待写入图号必须立刻变为新名！
            var handleBom = new BomItem {
                Selected = true,
                ModelPath = @"D:\桌面\SK26.01\设计的活\电葫芦手柄盒\手柄盒.psm",
                DraftPath = @"D:\桌面\SK26.01\设计的活\电葫芦手柄盒\手柄盒.dft",
                DrawingNo = "手柄盒",
                PartName = "电葫芦手柄盒",
                Material = "Q235-B", Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            handleBom.RawCustomProps["图号"] = "手柄盒";
            handleBom.RawCustomProps["零件名"] = "电葫芦手柄盒";
            handleBom.RawCustomProps["零件名称"] = "电葫芦手柄盒";
            var rHandle = WorkbenchRules.CreateRow(handleBom, noExist, hostCardFields);
            rHandle.Rename.SetNewBase("SK26.01-L0-OP10-01-100");
            var movedHandle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\桌面\SK26.01\设计的活\电葫芦手柄盒\手柄盒.psm", @"D:\桌面\SK26.01\设计的活\电葫芦手柄盒\SK26.01-L0-OP10-01-100.psm" },
                { @"D:\桌面\SK26.01\设计的活\电葫芦手柄盒\手柄盒.dft", @"D:\桌面\SK26.01\设计的活\电葫芦手柄盒\SK26.01-L0-OP10-01-100.dft" }
            };
            WorkbenchRules.ApplyRenamedPaths(new[] { rHandle }, movedHandle, noExist);
            Check(rHandle.Bom.DrawingNo == "SK26.01-L0-OP10-01-100" && rHandle.GetPropValue("图号") == "SK26.01-L0-OP10-01-100",
                "ApplyRenamedPaths updates Bom.DrawingNo and displayed 图号 when old Custom[图号] equaled old filename 手柄盒");
            Check(rHandle.IsPropEdited("图号") && rHandle.PropDirty,
                "ApplyRenamedPaths marks 图号 dirty so 写入属性 overwrites stale 手柄盒 in CAD");
            Check(rHandle.Bom.PartName == "电葫芦手柄盒", "ApplyRenamedPaths keeps human-readable PartName 电葫芦手柄盒");

            //    2b. 已有标准图号零件改号：SK26.01-SD-15-009 -> SK26.01-SD-15-019
            var renumBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-009.par",
                DrawingNo = "SK26.01-SD-15-009", PartName = "支架", Quantity = 1
            };
            renumBom.RawCustomProps["图号"] = "SK26.01-SD-15-009";
            var rRenum = WorkbenchRules.CreateRow(renumBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rRenum }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-SD-15-009.par", @"D:\proj\SK26.01-SD-15-019.par" }
            }, noExist);
            Check(rRenum.Bom.DrawingNo == "SK26.01-SD-15-019" && rRenum.IsPropEdited("图号"),
                "ApplyRenamedPaths updates 图号 when renumbering an already-coded part");

            //    2c. 非编码文件改非编码名但原文件已有不同公司图号：保留原公司图号不误覆盖
            var keepCodeBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\支架_v1.par",
                DrawingNo = "SK26.01-SD-15-009", PartName = "支架", Quantity = 1
            };
            keepCodeBom.RawCustomProps["图号"] = "SK26.01-SD-15-009";
            var rKeepCode = WorkbenchRules.CreateRow(keepCodeBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rKeepCode }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\支架_v1.par", @"D:\proj\支架_v2.par" }
            }, noExist);
            Check(rKeepCode.Bom.DrawingNo == "SK26.01-SD-15-009" && !rKeepCode.IsPropEdited("图号"),
                "ApplyRenamedPaths preserves distinct company DrawingNo when renaming between non-coded filenames");

            //    2d. 磁盘上已改名文件（SK26.01-L0-OP10-01-100.psm）但内部仍滞留旧 Custom["图号"]="手柄盒" 或旧项目/旧编号：
            //        打开即显示新图号、识别为未同步，一键写入自动覆写旧图号；同时保留「图号+中文名」文件名下以 Custom["图号"] 为准！
            Check(BomRules.IsPureCompanyDrawingNumber("SK26.01-L0-OP10-01-100")
                && BomRules.IsPureCompanyDrawingNumber("SK25.08-OLD-005")
                && BomRules.IsPureCompanyDrawingNumber("SK26.01-SD-15-009-1")
                && !BomRules.IsPureCompanyDrawingNumber("SK26.01-SD-15-009 气缸支架")
                && !BomRules.IsPureCompanyDrawingNumber("SK26.01-SD-15-009-气缸支架")
                && !BomRules.IsPureCompanyDrawingNumber("手柄盒"),
                "IsPureCompanyDrawingNumber distinguishes pure company drawing codes from drawing+Chinese-name or plain Chinese names");
            Check(WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-L0-OP10-01-100.psm", "手柄盒"),
                "ShouldPreferFileNameDrawingNo prefers company-coded filename over stale Chinese 图号");
            Check(WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-L0-OP10-01-100.psm", "SK26.01-L0-OP10-01-099"),
                "ShouldPreferFileNameDrawingNo prefers new pure company-coded filename when renumbered externally");
            Check(WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-L0-OP10-01-100.psm", "SK25.08-OLD-005"),
                "ShouldPreferFileNameDrawingNo prefers new project filename for copied old-project part");
            Check(!WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-SD-15-009 气缸支架.par", "SK26.01-SD-15-009")
                && !WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-SD-15-009-气缸支架.par", "SK26.01-SD-15-009")
                && !WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-SD-15-009_气缸支架.par", "SK26.01-SD-15-009"),
                "ShouldPreferFileNameDrawingNo preserves Custom[图号] on drawing-number + Chinese-name filenames");
            Check(!WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-L0-OP10-01-100.psm", "SK26.01-L0-OP10-01-100"),
                "ShouldPreferFileNameDrawingNo returns false when filename already equals Custom[图号]");
            var alreadyRenamedBom = new BomItem {
                Selected = true,
                ModelPath = @"D:\proj\SK26.01-L0-OP10-01-100.psm",
                DrawingNo = "SK26.01-L0-OP10-01-100",
                PartName = "电葫芦手柄盒", Material = "Q235-B", BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            alreadyRenamedBom.RawCustomProps["图号"] = "手柄盒";
            alreadyRenamedBom.RawCustomProps["零件名"] = "电葫芦手柄盒";
            alreadyRenamedBom.RawCustomProps["数量"] = "1";
            alreadyRenamedBom.RawCustomProps["批次"] = "第一批";
            alreadyRenamedBom.RawCustomProps["优先等级"] = "A";
            var rStaleDno = WorkbenchRules.CreateRow(alreadyRenamedBom, noExist, hostCardFields);
            Check(rStaleDno.GetPropValue("图号") == "SK26.01-L0-OP10-01-100", "stale non-code 图号 displays company-coded filename");
            Check(WorkbenchRules.IsFieldUnsynced(rStaleDno, "图号", userFields, hostCardFields), "stale non-code 图号 flagged unsynced");
            HashSet<string> owStale;
            var wStale = WorkbenchRules.CollectPropWrites(rStaleDno, userFields, false, hostCardFields, true, out owStale);
            Check(wStale.Any(kv => kv.Key == "图号" && kv.Value == "SK26.01-L0-OP10-01-100") && owStale.Contains("图号"),
                "CollectPropWrites overwrites stale 手柄盒 图号 with SK26.01-L0-OP10-01-100");
            rStaleDno.CommitPropWrites(wStale);
            Check(!WorkbenchRules.IsFieldUnsynced(rStaleDno, "图号", userFields, hostCardFields), "stale 图号 unsynced cleared after commit");

            //    2e. BomRules.Validate 对文件名与图号不一致发出非阻塞提醒，一致则无警告
            var mismatchItem = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-100.psm",
                DrawingNo = "手柄盒", PartName = "电葫芦手柄盒", Material = "Q235-B", Quantity = 1, Category = 6
            };
            var noDftOpt = new BomOptions { IncludeDraft = false, IncludeDwg = false, IncludeJpg = false, IncludePdf = false };
            var misIssues = BomRules.Validate(new[] { mismatchItem }, noDftOpt);
            Check(misIssues.Any(x => !x.Blocking && x.Message.Contains("不一致")), "Validate emits non-blocking warning when DrawingNo != filename");
            mismatchItem.DrawingNo = "SK26.01-L0-OP10-01-100";
            Check(BomRules.Validate(new[] { mismatchItem }, noDftOpt).Count == 0, "Validate emits 0 issues when DrawingNo matches filename");

            // 3. 八大类双向同步（表格改 6-钣金件 -> 写入 零件八大类="6类钣金"，外部刷新同步更新）与 PropQuantity 提交更新
            var catBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-102.psm",
                DrawingNo = "SK26.01-L0-OP10-01-102", PartName = "手柄盒", Material = "Q235-B",
                BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, PropQuantity = 1, Category = 1, CategoryManual = true, Batch = "第一批", Priority = "A"
            };
            catBom.RawCustomProps["零件八大类"] = "1类大焊接件";
            catBom.RawCustomProps["零件名"] = "手柄盒";
            catBom.RawCustomProps["图号"] = "SK26.01-L0-OP10-01-102";
            catBom.RawCustomProps["数量"] = "1";
            catBom.RawCustomProps["批次"] = "第一批";
            catBom.RawCustomProps["优先等级"] = "A";
            var rCat = WorkbenchRules.CreateRow(catBom, noExist, hostCardFields);
            rCat.SetCategory(6, true);
            Check(rCat.Bom.Category == 6 && rCat.IsCategoryEdited && rCat.PropDirty, "SetCategory(6) marks IsCategoryEdited and PropDirty");
            HashSet<string> owCat;
            var wCat = WorkbenchRules.CollectPropWrites(rCat, userFields, false, hostCardFields, true, out owCat);
            Check(wCat.Any(kv => kv.Key == "零件八大类" && kv.Value == "6类钣金") && owCat.Contains("零件八大类"),
                "SetCategory(6) schedules 零件八大类=6类钣金 write");
            rCat.SetCategory(1, true);
            Check(!rCat.IsCategoryEdited && !rCat.PropDirty, "reverting Category back to 1 clears IsCategoryEdited and PropDirty");
            // 外部刷新更新 零件八大类 -> Bom.Category 跟随
            var extCat = new Dictionary<string, string>(catBom.RawCustomProps, StringComparer.OrdinalIgnoreCase);
            extCat["零件八大类"] = "8类型材";
            Check(rCat.MergeExternalProps(extCat, null, "Q235-B", true, "", "") && rCat.Bom.Category == 8,
                "MergeExternalProps updates Bom.Category when CAD 零件八大类 changes");
            // CommitPropWrites 更新 PropQuantity
            rCat.SetPropValue("数量", "12");
            rCat.CommitPropWrites(new[] { new KeyValuePair<string, string>("数量", "12") });
            Check(rCat.Bom.PropQuantity == 12, "CommitPropWrites updates Bom.PropQuantity to 12");
            rCat.CommitPropWrites(new[] { new KeyValuePair<string, string>("数量", "") });
            Check(rCat.Bom.PropQuantity == 0, "CommitPropWrites resets Bom.PropQuantity to 0 when cleared");

            // 4. 改名边界（大小写改名、旧项目另存零件改为新公司图号、空白图号未勾选行改名）
            var caseBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\sk26.01-l0-op10-01-100.psm",
                DrawingNo = "sk26.01-l0-op10-01-100", PartName = "手柄盒", Quantity = 1
            };
            caseBom.RawCustomProps["图号"] = "sk26.01-l0-op10-01-100";
            var rCase = WorkbenchRules.CreateRow(caseBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rCase }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\sk26.01-l0-op10-01-100.psm", @"D:\proj\SK26.01-L0-OP10-01-100.psm" }
            }, noExist);
            Check(rCase.Bom.DrawingNo == "SK26.01-L0-OP10-01-100" && rCase.IsPropEdited("图号"),
                "ApplyRenamedPaths handles case-only rename and marks 图号 dirty");

            var oldProjBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\手柄盒.psm",
                DrawingNo = "SK25.08-OLD-005", PartName = "手柄盒", Quantity = 1
            };
            oldProjBom.RawCustomProps["图号"] = "SK25.08-OLD-005";
            var rOldProj = WorkbenchRules.CreateRow(oldProjBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rOldProj }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\手柄盒.psm", @"D:\proj\SK26.01-L0-OP10-01-100.psm" }
            }, noExist);
            Check(rOldProj.Bom.DrawingNo == "SK26.01-L0-OP10-01-100" && rOldProj.IsPropEdited("图号"),
                "ApplyRenamedPaths replaces stale copied-project 图号 when renaming file to a company drawing number");

            var blankUnselBom = new BomItem {
                Selected = false, ModelPath = @"D:\proj\新零件.par",
                DrawingNo = "新零件", PartName = "新零件", Quantity = 1
            };
            var rBlankUnsel = WorkbenchRules.CreateRow(blankUnselBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rBlankUnsel }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\新零件.par", @"D:\proj\SK26.01-L0-OP10-01-108.par" }
            }, noExist);
            Check(rBlankUnsel.Bom.DrawingNo == "SK26.01-L0-OP10-01-108" && rBlankUnsel.IsPropEdited("图号") && rBlankUnsel.PropDirty,
                "ApplyRenamedPaths queues 图号 write even for unselected part with empty original Custom[图号]");

            // 5. 八大类多键并存优先级与双写防反弹、RevertAllEdits 恢复自动分类、记忆未同步、以及 MergeExternalProps 清除/作者优先
            var dualCatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-103.psm",
                DrawingNo = "SK26.01-L0-OP10-01-103", PartName = "钣金罩", Material = "Q235-B",
                BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Category = 6, CategoryManual = true, CategoryReason = "来自属性卡",
                Batch = "第一批", Priority = "A"
            };
            dualCatBom.RawCustomProps["八大类类别"] = "1";
            dualCatBom.RawCustomProps["零件八大类"] = "6类钣金";
            dualCatBom.RawCustomProps["零件名"] = "钣金罩";
            dualCatBom.RawCustomProps["图号"] = "SK26.01-L0-OP10-01-103";
            dualCatBom.RawCustomProps["数量"] = "1";
            dualCatBom.RawCustomProps["批次"] = "第一批";
            dualCatBom.RawCustomProps["优先等级"] = "A";
            var rDualCat = WorkbenchRules.CreateRow(dualCatBom, noExist, hostCardFields);
            Check(rDualCat.OrigCategoryPropValue() == "6类钣金", "OrigCategoryPropValue prefers host 零件八大类 over legacy 八大类类别");
            rDualCat.SetCategory(4, true);
            HashSet<string> owDualCat;
            var wDualCat = WorkbenchRules.CollectPropWrites(rDualCat, userFields, false, hostCardFields, true, out owDualCat);
            Check(wDualCat.Any(kv => kv.Key == "零件八大类" && kv.Value == "4类小机加件")
                && wDualCat.Any(kv => kv.Key == "八大类类别" && kv.Value == "4类小机加件"),
                "CollectPropWrites mirrors category edit to both 零件八大类 and legacy 八大类类别");
            rDualCat.CommitPropWrites(wDualCat, owDualCat);
            Check(rDualCat.Bom.CategoryReason == "来自属性卡" && rDualCat.Bom.RawCustomProps["八大类类别"] == "4类小机加件",
                "CommitPropWrites syncs CategoryReason and mirrored category keys");

            // RevertAllEdits 恢复无属性卡分类时的自动分类结果（.psm 默认自动归 6 类钣金件）
            var revCatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-104.psm",
                DrawingNo = "SK26.01-L0-OP10-01-104", PartName = "弯板", Quantity = 1,
                Category = 6, CategoryManual = false, CategoryReason = "钣金文件（.psm）"
            };
            var rRevCat = WorkbenchRules.CreateRow(revCatBom, noExist, hostCardFields);
            rRevCat.SetCategory(3, true);
            Check(rRevCat.Bom.Category == 3 && rRevCat.Bom.CategoryManual && rRevCat.IsCategoryEdited, "SetCategory(3) marks manual edit");
            rRevCat.RevertAllEdits();
            Check(rRevCat.Bom.Category == 6 && !rRevCat.Bom.CategoryManual && !rRevCat.IsCategoryEdited,
                "RevertAllEdits resets CategoryManual and restores auto-classified category 6 for .psm");

            // 记忆恢复的手动八大类在文件仍为旧值时触发 IsCategoryUnsynced 并排队写入 零件八大类
            var memCatBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-105.psm",
                DrawingNo = "SK26.01-L0-OP10-01-105", PartName = "护罩", Material = "Q235-B",
                BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Category = 6, CategoryManual = true, CategoryReason = "记忆（上次手动指定）",
                Batch = "第一批", Priority = "A"
            };
            memCatBom.RawCustomProps["零件八大类"] = "1类大焊接件";
            memCatBom.RawCustomProps["零件名"] = "护罩";
            memCatBom.RawCustomProps["图号"] = "SK26.01-L0-OP10-01-105";
            memCatBom.RawCustomProps["数量"] = "1";
            memCatBom.RawCustomProps["批次"] = "第一批";
            memCatBom.RawCustomProps["优先等级"] = "A";
            var rMemCat = WorkbenchRules.CreateRow(memCatBom, noExist, hostCardFields);
            Check(WorkbenchRules.IsCategoryUnsynced(rMemCat, hostCardFields) && WorkbenchRules.HasUnsyncedCoreProps(rMemCat, userFields, hostCardFields),
                "memory-restored manual category differing from file 零件八大类 flags IsCategoryUnsynced");
            HashSet<string> owMemCat;
            var wMemCat = WorkbenchRules.CollectPropWrites(rMemCat, userFields, false, hostCardFields, true, out owMemCat);
            Check(wMemCat.Any(kv => kv.Key == "零件八大类" && kv.Value == "6类钣金") && owMemCat.Contains("零件八大类"),
                "CollectPropWrites writes memory-restored category to 零件八大类");
            rMemCat.CommitPropWrites(wMemCat, owMemCat);
            Check(!WorkbenchRules.IsCategoryUnsynced(rMemCat, hostCardFields) && rMemCat.Bom.CategoryReason == "来自属性卡",
                "CommitPropWrites clears IsCategoryUnsynced");

            // MergeExternalProps：CAD 清空 零件八大类/项目名称/设计 时同步清空对应提示，且 StandardOriginal["作者"] 优先于旧 Custom["设计"]
            var extAuthStd = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "作者", "苏英治" } };
            var extAuthCust = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "零件八大类", "" }, { "设计", "旧人" }, { "项目名称", "" }, { "零件名", "护罩" }
            };
            rMemCat.Bom.ProjectNameHint = "旧项目";
            rMemCat.Bom.DesignerHint = "旧人";
            Check(rMemCat.MergeExternalProps(extAuthCust, extAuthStd, "Q235-B", true, "", ""),
                "MergeExternalProps detects cleared 零件八大类/项目名称 and updated StandardOriginal[作者]");
            Check(!rMemCat.Bom.CategoryManual && rMemCat.Bom.Category == 6,
                "MergeExternalProps resets CategoryManual and reclassifies when CAD clears 零件八大类");
            Check(rMemCat.Bom.ProjectNameHint == "" && rMemCat.Bom.DesignerHint == "苏英治",
                "MergeExternalProps clears stale ProjectNameHint and prefers StandardOriginal[作者] over stale Custom[设计]");

            // 6. TryGetUnsyncedStandardOrSiblingWrite：仅配置「作者」列时反馈隐藏「设计」待同步，英文 Author 编辑同步「设计」
            var hiddenSibBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-106.psm",
                DrawingNo = "SK26.01-L0-OP10-01-106", PartName = "盖板", Material = "Q235-B",
                BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            hiddenSibBom.RawStandardProps["作者"] = "苏英治";
            hiddenSibBom.RawCustomProps["设计"] = "";
            hiddenSibBom.RawCustomProps["零件名"] = "盖板";
            hiddenSibBom.RawCustomProps["图号"] = "SK26.01-L0-OP10-01-106";
            hiddenSibBom.RawCustomProps["数量"] = "1";
            hiddenSibBom.RawCustomProps["批次"] = "第一批";
            hiddenSibBom.RawCustomProps["优先等级"] = "A";
            var rHidSib = WorkbenchRules.CreateRow(hiddenSibBom, noExist, hostCardFields);
            string sibKey, sibVal;
            Check(WorkbenchRules.TryGetUnsyncedStandardOrSiblingWrite(rHidSib, "作者", userFields, out sibKey, out sibVal)
                && sibKey == "设计" && sibVal == "苏英治"
                && WorkbenchRules.IsFieldUnsynced(rHidSib, "作者", userFields, hostCardFields),
                "hidden empty Custom[设计] surfaces as unsynced on visible 作者 column");
            rHidSib.SetPropValue("Author", "李四");
            HashSet<string> owEngAuth;
            var wEngAuth = WorkbenchRules.CollectPropWrites(rHidSib, new[] { "Author" }, false, hostCardFields, true, out owEngAuth);
            Check(wEngAuth.Any(kv => kv.Key == "设计" && kv.Value == "李四") && owEngAuth.Contains("设计"),
                "editing English Author column syncs sibling Custom[设计]");

            // CommitPropWrites(writes, ow)：fillMissing 补空「设计」不覆盖 StandardOriginal["作者"]
            var rNoClobber = WorkbenchRules.CreateRow(hiddenSibBom, noExist, hostCardFields);
            rNoClobber.Prop.Original.Remove("设计");
            rNoClobber.Bom.RawCustomProps.Remove("设计");
            var owPartOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "零件名" };
            rNoClobber.CommitPropWrites(new[] {
                new KeyValuePair<string, string>("设计", ""),
                new KeyValuePair<string, string>("零件名", "新盖板")
            }, owPartOnly);
            Check(rNoClobber.Prop.StandardOriginal["作者"] == "苏英治" && rNoClobber.Bom.RawStandardProps["作者"] == "苏英治",
                "CommitPropWrites with overwriteKeys does not let fillMissing empty 设计 wipe StandardOriginal[作者]");

            // 7. Round 2 回归：工作台连续改名（未先写入属性）不滞留上一次中间名 + 改回原名自动消脏 + 保留「图号+中文名」
            var contBom = new BomItem {
                Selected = true,
                ModelPath = @"D:\proj\手柄盒.psm",
                DrawingNo = "手柄盒",
                PartName = "电葫芦手柄盒",
                Quantity = 1
            };
            contBom.RawCustomProps["图号"] = "手柄盒";
            contBom.RawCustomProps["零件名"] = "电葫芦手柄盒";
            var rCont = WorkbenchRules.CreateRow(contBom, noExist, hostCardFields);
            // 第一次改名：手柄盒 -> SK26.01-L0-OP10-01-100（不点写入属性）
            WorkbenchRules.ApplyRenamedPaths(new[] { rCont }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\手柄盒.psm", @"D:\proj\SK26.01-L0-OP10-01-100.psm" }
            }, noExist);
            Check(rCont.Bom.DrawingNo == "SK26.01-L0-OP10-01-100" && rCont.GetPropValue("图号") == "SK26.01-L0-OP10-01-100" && rCont.IsPropEdited("图号"),
                "continuous rename step 1 updates DrawingNo to 100 and marks 图号 dirty");
            // 第二次改名：SK26.01-L0-OP10-01-100 -> SK26.01-L0-OP10-01-101（仍未写入属性）
            WorkbenchRules.ApplyRenamedPaths(new[] { rCont }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-L0-OP10-01-100.psm", @"D:\proj\SK26.01-L0-OP10-01-101.psm" }
            }, noExist);
            Check(rCont.Bom.DrawingNo == "SK26.01-L0-OP10-01-101" && rCont.GetPropValue("图号") == "SK26.01-L0-OP10-01-101" && rCont.IsPropEdited("图号"),
                "continuous rename step 2 advances DrawingNo and Edited[图号] to 101 without sticking at 100");
            // 改回原名 手柄盒：Edited[图号] 自动消脏
            WorkbenchRules.ApplyRenamedPaths(new[] { rCont }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-L0-OP10-01-101.psm", @"D:\proj\手柄盒.psm" }
            }, noExist);
            Check(rCont.Bom.DrawingNo == "手柄盒" && !rCont.IsPropEdited("图号") && !rCont.PropDirty,
                "renaming back to original 手柄盒 clears dirty Edited[图号]");

            // 用户曾把 图号 手改到等于 oldBase 后再改名，也应同步到新名
            var preEditBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\手柄盒.psm", DrawingNo = "OLD-X", PartName = "手柄盒", Quantity = 1
            };
            preEditBom.RawCustomProps["图号"] = "OLD-X";
            var rPreEdit = WorkbenchRules.CreateRow(preEditBom, noExist, hostCardFields);
            rPreEdit.SetPropValue("图号", "手柄盒");
            WorkbenchRules.ApplyRenamedPaths(new[] { rPreEdit }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\手柄盒.psm", @"D:\proj\SK26.01-L0-OP10-01-102.psm" }
            }, noExist);
            Check(rPreEdit.Bom.DrawingNo == "SK26.01-L0-OP10-01-102" && rPreEdit.GetPropValue("图号") == "SK26.01-L0-OP10-01-102",
                "ApplyRenamedPaths updates 图号 when user had edited 图号 to match oldBase prior to rename");

            // 给标准图号文件名追加中文后缀（SK26.01-SD-15-009 -> SK26.01-SD-15-009 气缸支架）：保留 Custom[图号]=SK26.01-SD-15-009
            var sufBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-009.par",
                DrawingNo = "SK26.01-SD-15-009", PartName = "气缸支架", Quantity = 1
            };
            sufBom.RawCustomProps["图号"] = "SK26.01-SD-15-009";
            var rSuf = WorkbenchRules.CreateRow(sufBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rSuf }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-SD-15-009.par", @"D:\proj\SK26.01-SD-15-009 气缸支架.par" }
            }, noExist);
            Check(rSuf.Bom.DrawingNo == "SK26.01-SD-15-009" && !rSuf.IsPropEdited("图号"),
                "ApplyRenamedPaths preserves Custom[图号] when appending Chinese name suffix after same company drawing code");

            // 8. Round 2 回归：复制旧项目件打开即同步为新纯公司图号 + 大写 AUTHOR & 通用 Custom[设计]="admin" 检出并覆写 + fillMissing 顺序
            var copiedOldBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-200.psm",
                DrawingNo = "SK26.01-L0-OP10-01-200", PartName = "手柄盒", Material = "Q235-B",
                BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            copiedOldBom.RawCustomProps["图号"] = "SK25.08-OLD-005";
            copiedOldBom.RawCustomProps["零件名"] = "手柄盒";
            copiedOldBom.RawCustomProps["数量"] = "1";
            copiedOldBom.RawCustomProps["批次"] = "第一批";
            copiedOldBom.RawCustomProps["优先等级"] = "A";
            copiedOldBom.RawStandardProps["作者"] = "admin";
            copiedOldBom.RawCustomProps["AUTHOR"] = "苏英治";
            copiedOldBom.RawCustomProps["设计"] = "admin";
            var rCopiedOld = WorkbenchRules.CreateRow(copiedOldBom, noExist, hostCardFields);
            Check(rCopiedOld.GetPropValue("图号") == "SK26.01-L0-OP10-01-200"
                && WorkbenchRules.IsFieldUnsynced(rCopiedOld, "图号", userFields, hostCardFields),
                "copied old-project part with new pure company filename displays new DrawingNo and flags 图号 unsynced");
            Check(WorkbenchRules.IsFieldUnsynced(rCopiedOld, "作者", userFields, hostCardFields),
                "uppercase AUTHOR + generic Custom[设计]=admin flags 作者 unsynced in workbench");
            HashSet<string> owCopied;
            var wCopied = WorkbenchRules.CollectPropWrites(rCopiedOld, userFields, false, hostCardFields, true, out owCopied);
            Check(wCopied.Any(kv => kv.Key == "图号" && kv.Value == "SK26.01-L0-OP10-01-200") && owCopied.Contains("图号")
                && wCopied.Any(kv => kv.Key == "作者" && kv.Value == "苏英治") && owCopied.Contains("作者")
                && wCopied.Any(kv => kv.Key == "设计" && kv.Value == "苏英治") && owCopied.Contains("设计"),
                "CollectPropWrites overwrites stale SK25.08-OLD-005 图号, SummaryInformation 作者, and generic admin 设计");

            // fillMissing=true + 编辑 作者（文件尚无 设计）写入 设计=苏英治 而非空串；SetPropValue("Author") 更新 DesignerHint 且 RevertAllEdits 恢复
            var rFillAuth = WorkbenchRules.CreateRow(new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-201.psm",
                DrawingNo = "SK26.01-L0-OP10-01-201", PartName = "支架", Quantity = 1,
                RawStandardProps = { { "作者", "张三" }, { "版本号", "A" } }
            }, noExist, hostCardFields);
            rFillAuth.SetPropValue("Author", "苏英治");
            Check(rFillAuth.Bom.DesignerHint == "苏英治", "SetPropValue(Author) updates Bom.DesignerHint");
            var tplProps = rFillAuth.EffectiveTemplateProps();
            Check(tplProps["作者"] == "苏英治" && tplProps["Author"] == "苏英治" && tplProps["Revision"] == "A",
                "EffectiveTemplateProps exposes both canonical and English standard property aliases");
            HashSet<string> owFillAuth;
            var wFillAuth = WorkbenchRules.CollectPropWrites(rFillAuth, new[] { "设计", "作者", "备注" }, true, hostCardFields, true, out owFillAuth);
            Check(wFillAuth.Any(kv => kv.Key == "设计" && kv.Value == "苏英治") && owFillAuth.Contains("设计")
                && !wFillAuth.Any(kv => kv.Key == "设计" && kv.Value == "")
                && wFillAuth.Any(kv => kv.Key == "备注" && kv.Value == "") && !owFillAuth.Contains("备注"),
                "QuickBom CollectPropWrites with fillMissing=true writes mirrored 设计=苏英治 before filling missing 备注");
            rFillAuth.RevertAllEdits();
            Check(rFillAuth.Bom.DesignerHint == "张三" && !rFillAuth.PropDirty,
                "RevertAllEdits restores original DesignerHint from StandardOriginal[作者]");

            // 9. Round 3 回归：「图号+中文名」复制旧项目件 / 外部改号 / 连续改名 + 权威标准属性模板优先 + 英文 Author 首选键
            Check(BomRules.ExtractCompanyDrawingNumber("SK26.01-SD-15-009 气缸支架") == "SK26.01-SD-15-009"
                && BomRules.ExtractCompanyDrawingNumber("SK26.01-SD-15-009-气缸支架") == "SK26.01-SD-15-009"
                && BomRules.ExtractCompanyDrawingNumber("SK26.01-SD-15-009_气缸支架") == "SK26.01-SD-15-009"
                && BomRules.ExtractCompanyDrawingNumber("SK26.01-L0-OP10-01-100") == "SK26.01-L0-OP10-01-100"
                && BomRules.ExtractCompanyDrawingNumber("手柄盒") == "",
                "ExtractCompanyDrawingNumber extracts leading company drawing code across pure and code+Chinese filenames");
            Check(WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-SD-15-010 气缸支架.par", "SK25.08-OLD-005")
                && WorkbenchRules.ShouldPreferFileNameDrawingNo(@"D:\proj\SK26.01-SD-15-010 气缸支架.par", "SK26.01-SD-15-009")
                && WorkbenchRules.PreferredFileNameDrawingNo(@"D:\proj\SK26.01-SD-15-010 气缸支架.par") == "SK26.01-SD-15-010",
                "ShouldPreferFileNameDrawingNo detects copied/renumbered code+Chinese filename and resolves new drawing code");
            var cnCopiedBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-010 气缸支架.par",
                DrawingNo = "SK26.01-SD-15-010", PartName = "气缸支架", Material = "Q235-B",
                BaselineMaterial = "Q235-B", BaselineMaterialLoaded = true,
                Quantity = 1, OccCount = 1, Batch = "第一批", Priority = "A"
            };
            cnCopiedBom.RawCustomProps["图号"] = "SK25.08-OLD-005";
            cnCopiedBom.RawCustomProps["零件名"] = "气缸支架";
            cnCopiedBom.RawCustomProps["数量"] = "1";
            cnCopiedBom.RawCustomProps["批次"] = "第一批";
            cnCopiedBom.RawCustomProps["优先等级"] = "A";
            var rCnCopied = WorkbenchRules.CreateRow(cnCopiedBom, noExist, hostCardFields);
            Check(rCnCopied.GetPropValue("图号") == "SK26.01-SD-15-010"
                && WorkbenchRules.IsFieldUnsynced(rCnCopied, "图号", userFields, hostCardFields),
                "code+Chinese copied old-project part displays new code SK26.01-SD-15-010 and flags 图号 unsynced");
            HashSet<string> owCnCopied;
            var wCnCopied = WorkbenchRules.CollectPropWrites(rCnCopied, userFields, false, hostCardFields, true, out owCnCopied);
            Check(wCnCopied.Any(kv => kv.Key == "图号" && kv.Value == "SK26.01-SD-15-010") && owCnCopied.Contains("图号"),
                "CollectPropWrites overwrites stale SK25.08-OLD-005 with SK26.01-SD-15-010 on code+Chinese filename");

            // 工作台内连续改号「图号+中文名」：-009 气缸支架 -> -010 气缸支架 -> -011 气缸支架 -> -009 气缸支架；仅改中文后缀保持图号不动
            var cnRenumBom = new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-SD-15-009 气缸支架.par",
                DrawingNo = "SK26.01-SD-15-009", PartName = "气缸支架", Quantity = 1
            };
            cnRenumBom.RawCustomProps["图号"] = "SK26.01-SD-15-009";
            var rCnRenum = WorkbenchRules.CreateRow(cnRenumBom, noExist, hostCardFields);
            WorkbenchRules.ApplyRenamedPaths(new[] { rCnRenum }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-SD-15-009 气缸支架.par", @"D:\proj\SK26.01-SD-15-010 气缸支架.par" }
            }, noExist);
            Check(rCnRenum.Bom.DrawingNo == "SK26.01-SD-15-010" && rCnRenum.GetPropValue("图号") == "SK26.01-SD-15-010" && rCnRenum.IsPropEdited("图号"),
                "ApplyRenamedPaths step 1 updates 图号 to SK26.01-SD-15-010 when renumbering code+Chinese filename");
            WorkbenchRules.ApplyRenamedPaths(new[] { rCnRenum }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-SD-15-010 气缸支架.par", @"D:\proj\SK26.01-SD-15-011 气缸支架.par" }
            }, noExist);
            Check(rCnRenum.Bom.DrawingNo == "SK26.01-SD-15-011" && rCnRenum.GetPropValue("图号") == "SK26.01-SD-15-011" && rCnRenum.IsPropEdited("图号"),
                "ApplyRenamedPaths step 2 advances code+Chinese 图号 continuously to SK26.01-SD-15-011");
            WorkbenchRules.ApplyRenamedPaths(new[] { rCnRenum }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-SD-15-011 气缸支架.par", @"D:\proj\SK26.01-SD-15-009 气缸支架.par" }
            }, noExist);
            Check(rCnRenum.Bom.DrawingNo == "SK26.01-SD-15-009" && !rCnRenum.IsPropEdited("图号"),
                "ApplyRenamedPaths clears dirty 图号 when code+Chinese file is renamed back to original code");
            WorkbenchRules.ApplyRenamedPaths(new[] { rCnRenum }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { @"D:\proj\SK26.01-SD-15-009 气缸支架.par", @"D:\proj\SK26.01-SD-15-009 气缸支架改.par" }
            }, noExist);
            Check(rCnRenum.Bom.DrawingNo == "SK26.01-SD-15-009" && !rCnRenum.IsPropEdited("图号"),
                "ApplyRenamedPaths preserves 图号 when only Chinese suffix changes on code+Chinese filename");

            // EffectiveTemplateProps 优先权威 StandardOriginal["作者"] 盖掉陈旧 Custom["Author"]；PreferredPropKeys 含英文 Author 时 DesignerHint 优先标准作者
            var enPrefSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Author" };
            var rEnPref = WorkbenchRules.CreateRow(new BomItem {
                Selected = true, ModelPath = @"D:\proj\SK26.01-L0-OP10-01-202.psm",
                DrawingNo = "SK26.01-L0-OP10-01-202", PartName = "支座", Material = "Q235-B", Quantity = 1,
                RawStandardProps = { { "作者", "苏英治" } },
                RawCustomProps = { { "Author", "admin" }, { "设计", "旧同事" } }
            }, noExist, enPrefSet);
            var enTpl = rEnPref.EffectiveTemplateProps();
            Check(enTpl["Author"] == "苏英治" && enTpl["作者"] == "苏英治" && enTpl["Material"] == "Q235-B",
                "EffectiveTemplateProps overwrites stale Custom[Author]=admin with authoritative StandardOriginal[作者]=苏英治");
            rEnPref.SyncBomFromPropOriginal();
            Check(rEnPref.Bom.DesignerHint == "苏英治",
                "ResolveOrigDesignerHint honors English Author preference in PreferredPropKeys over stale Custom[设计]");
        }

        static string ReadEntry(ZipArchive z, string path) {
            using (var s = z.GetEntry(path).Open())
            using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }
    }
}
