using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;

namespace TianGongCadSuite {
    // Lineup 新功能纯逻辑与 OpenXML 全链路测试（无 CAD / Office 依赖）
    public static class LineupXlsxPureTests {
        static int passed;
        static void Assert(bool ok, string label) {
            if (!ok) throw new Exception("LineupXlsxPureTests FAIL: " + label);
            passed++;
        }

        // 最小合法 1x1 红色 PNG 与 16x10 钢蓝色 PNG 字节（纯逻辑与 COM 测试共用，零 System.Drawing 依赖）
        static readonly byte[] TinyPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        static readonly byte[] SamplePng16x10 = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAABAAAAAKCAIAAAAy3EnLAAAAFElEQVR42mNwa9pCEmIY1TA0NQAAFfftgYs6GPAAAAAASUVORK5CYII=");

        public static void Run() {
            passed = 0;
            TestSeedAndMatching();
            TestNumberingValvesAndSensors();
            TestAuditRules();
            TestCadLayoutNonCrossing();
            TestXlsxExportAndRoundTrip();
            TestRevisionChangelogAndBomDiff();
            TestSharedGridParserAndSheetPickers();
            TestTsdEncryptedDetection();
            TestSingleRowHeightEstimation();
            TestImportSyncAndPersistence();
            TestRecordLabelsAndParentCylinderDisplay();
            TestCrossPageDeduplicationAndAudit();
            TestDynamicBomFormulasAndExistingFilter();
            TestChineseSectionAndFlatBomImport();
            TestMechanismGroupingChildSensorsAndAutoMatch();
            TestZeroFrictionLocalWorkbookAndV3Robustness();
            Console.WriteLine("LineupXlsxPureTests PASSED " + passed);
        }

        static void TestSeedAndMatching() {
            var seed = LineupModelCatalog.LoadSeed(null);
            if (seed.Entries.Count > 0) {
                Assert(seed.Entries.Count >= 120, "embedded seed catalog has >= 120 real entries (" + seed.Entries.Count + ")");
                Assert(!seed.Entries.Any(e => e.Model.Contains("(0_0)") || e.Model == "吸钉气缸"), "seed catalog has no dirty CAD suffixes or pure Chinese names");
                var cyl = seed.MatchByFileName("CDQ2B50H-50TL-SL-DNV9002(0_0).par");
                Assert(cyl != null && cyl.Category == "气缸" && cyl.Brand == "SMC", "fuzzy match cylinder filename");
                var sen = seed.MatchByFileName("D_M9PSAPC_1.par");
                Assert(sen != null && sen.Brand == "SMC" && sen.Connector == "M8/3针", "fuzzy match sensor filename with underscores");
                var gen = seed.MatchByFileName("WLG2-LD-DGJ03.par");
                Assert(gen != null && gen.Category == "普通传感器" && gen.Connector == "M12/4针", "fuzzy match limit switch");
            }
            // 无论是否嵌入私有种子文件，匹配算法本身必须稳定可用
            var synthetic = new LineupModelCatalog();
            synthetic.Entries.Add(new LineupModelEntry { Category = "气缸", Model = "CDM2B40-100Z", Brand = "SMC" });
            synthetic.Entries.Add(new LineupModelEntry { Category = "气缸传感器", Model = "D-M9PSAPC", Brand = "SMC", Connector = "M8/3针" });
            Assert(synthetic.MatchByFileName("CDM2B40-100Z(0_0)_0.par") != null, "synthetic match strips (0_0)_0 suffix");
            Assert(synthetic.MatchByFileName("D_M9PSAPC.par") != null, "synthetic match normalizes underscores and hyphens");

            var p = new LineupProject();
            p.InferMetadataFromAssembly(@"C:\Work\SK26.01-OK170-总装配.asm");
            Assert(p.ProjectCode == "SK26.01" && p.StationCode == "OK170" && p.NumberPrefix == "OK170", "infer project & station from asm filename");

            var p2 = new LineupProject();
            p2.InferMetadataFromAssembly(@"C:\Work\SK26.01-C11-主线体.asm");
            Assert(p2.ProjectCode == "SK26.01" && p2.StationCode == "C11", "infer line station C11 from asm filename");
        }

        static void TestNumberingValvesAndSensors() {
            var p = new LineupProject();
            LineupNumbering.SetIsland(p, "OK270", 1, "SS5Y5-20-05", "汇流排");
            LineupNumbering.SetIsland(p, "OK270", 2, "SS5Y5-10SDAN-12BS-C6", "阀岛");
            LineupNumbering.SetIsland(p, "OK270", 3, "", "单片阀");

            Assert(LineupNumbering.ValveNumberForCylinder("OK270-Y1C01") == "OK270-Y1V01", "valve number for single cyl");
            Assert(LineupNumbering.ValveNumberForCylinder("OK270-Y1C02-1") == "OK270-Y1V02", "valve number for paired cyl -1");
            Assert(LineupNumbering.ValveNumberForCylinder("OK270-Y2C02a") == "OK270-Y2V02", "valve number for blow port a");

            var c1 = new LineupRecord { Category = "气缸", Number = "OK270-Y1C01", Description = "阻挡气缸", Model = "CDQ2B50-20TZ", Brand = "SMC", Home = "缩回", Mounting = "水平安装", Notes = "进料段" };
            var c2a = new LineupRecord { Category = "气缸", Number = "OK270-Y1C02-1", Description = "插销气缸", Model = "CDQ2A63-50DMZ", Brand = "SMC", Home = "缩回", Mounting = "竖直向下", Notes = "定位模块" };
            var c2b = new LineupRecord { Category = "气缸", Number = "OK270-Y1C02-2", Description = "插销气缸", Model = "CDQ2A63-50DMZ", Brand = "SMC", Home = "缩回", Mounting = "竖直向下", Notes = "定位模块" };
            var c3 = new LineupRecord { Category = "气缸", Number = "OK270-Y2C01", Description = "顶升气缸", Model = "MGPM40-75Z", Brand = "SMC", Home = "缩回", Mounting = "垂直朝上", Notes = "顶升机构" };
            p.Records.AddRange(new[] { c1, c2a, c2b, c3 });

            int valvesAdded = LineupNumbering.GenerateValves(p, new[] { c1.Id, c2a.Id, c2b.Id, c3.Id });
            Assert(valvesAdded == 3, "paired -1/-2 cylinders share 1 valve (3 valves generated)");
            var v1 = p.Records.Single(r => r.Number == "OK270-Y1V01");
            var v2 = p.Records.Single(r => r.Number == "OK270-Y1V02");
            var v3 = p.Records.Single(r => r.Number == "OK270-Y2V01");
            Assert(v1.Parameters == "阻挡气缸" && v2.Parameters == "插销气缸", "valve parameters populated from cylinder description");
            Assert(c2a.ValveId == v2.Id && c2b.ValveId == v2.Id, "both paired cylinders linked to shared valve");
            Assert(LineupNumbering.IslandLabel(p, v1) == "汇流排：SS5Y5-20-05", "manifold label formatted");
            Assert(LineupNumbering.IslandLabel(p, v3) == "阀岛：SS5Y5-10SDAN-12BS-C6", "island label formatted");

            var vSingle = new LineupRecord { Category = "阀片", Number = "OK270-Y3V01" };
            Assert(LineupNumbering.IslandLabel(p, vSingle) == "单片阀", "single valve label formatted");

            int senAdded = LineupNumbering.SensorPairs(p, new[] { c1.Id });
            Assert(senAdded == 2, "H/W sensor pair created");
            var s1h = p.Records.Single(r => r.Number == "OK270-Y1C01H");
            Assert(s1h.Notes == "进料段", "sensor copies cylinder notes");

            int multiAdded = LineupNumbering.SensorPairsMulti(p, new[] { c3.Id }, 2);
            Assert(multiAdded == 4 && p.Records.Any(r => r.Number == "OK270-Y2C01H2") && p.Records.Any(r => r.Number == "OK270-Y2C01W2"), "multi sensor pairs H1/W1/H2/W2 generated");
        }

        static void TestAuditRules() {
            var p = new LineupProject();
            p.Records.Add(new LineupRecord { Category = "气缸", Number = "OK170-Y1C01", Description = "阻挡气缸" }); // 缺型号/原位/安装/阀片/传感器
            p.Records.Add(new LineupRecord { Category = "气缸", Number = "OK170-Y1C01", Description = "重复" }); // 重复编号
            p.Records.Add(new LineupRecord { Category = "气缸", Number = "OK170-Y3C01", Description = "真空吸盘", Model = "ZP3C2-T32J2FSJB10", Brand = "SMC", Home = "非真空", Mounting = "垂直朝下" });
            p.Records.Add(new LineupRecord { Category = "阀片", Number = "OK170-Y3V01", Description = "真空发生器", Model = "ZK2H15", Brand = "SMC", Mounting = "阀组：ZK2H15" });
            p.Records.Add(new LineupRecord { Category = "阀片", Number = "OK170-Y4V01", Description = "主气管" });
            p.Records.Add(new LineupRecord { Category = "其他电气件", Number = "E01", Description = "按钮盒", Model = "电气提供" }); // 缺孔位提示
            var r = LineupAudit.Run(p);
            Assert(r.ErrorCount >= 2, "duplicate number flagged as Error");
            Assert(r.Issues.Any(i => i.RuleCode == "CYL_NO_VALVE"), "missing valve detected");
            Assert(r.Issues.Any(i => i.RuleCode == "CYL_NO_SENSOR" && i.Number == "OK170-Y1C01"), "missing H/W sensor detected on regular cylinder");
            Assert(!r.Issues.Any(i => i.RuleCode == "CYL_NO_SENSOR" && i.Number == "OK170-Y3C01"), "vacuum cup does not falsely require H/W magnetic sensors");
            Assert(!r.Issues.Any(i => i.RuleCode == "VALVE_FIELD" && i.Number == "OK170-Y4V01"), "main air pipe row does not falsely require valve model");
            Assert(r.Issues.Any(i => i.RuleCode == "BTN_BOX_DESC"), "button box missing hole count hint");
            Assert(r.Checklist.Count == 8, "8-item company audit checklist generated");
        }

        static void TestCadLayoutNonCrossing() {
            // 10 个密集聚集在同一 Y 附近的点 + 1 个未识别点，验证单调无重叠且左右分栏无交叉
            var ideal = new[] { 10, 10, 10, 10, 10, 11, 11, 39, 40, 41 };
            var solved = LineupCadLayout.SolveMonotonicRows(ideal, 4, 41);
            Assert(solved.Length == ideal.Length, "monotonic solver length matches");
            for (int i = 0; i < solved.Length; i++) {
                Assert(solved[i] >= 4 && solved[i] <= 41, "row within bounds");
                if (i > 0) Assert(solved[i] > solved[i - 1], "strictly increasing non-overlapping rows");
            }

            var page = new LineupCadPage { Name = "测试页", Width = 1600, Height = 1000 };
            for (int i = 0; i < 6; i++) {
                page.Points.Add(new LineupLocationPoint { Id = "L" + i, Number = "OK170-Y1C0" + (i + 1), State = "ok", X = 0.22, Y = 0.20 + i * 0.02 });
                page.Points.Add(new LineupLocationPoint { Id = "R" + i, Number = "SE0" + (i + 1), State = "ok", X = 0.78, Y = 0.15 + i * 0.12 });
            }
            page.Points.Add(new LineupLocationPoint { Id = "U1", Number = "E01", State = "unresolved", Reason = "遮挡" });

            var plan = LineupCadLayout.Solve(page, 1, null, null, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { { "OK170-Y1C01", 3 } });
            Assert(LineupCadLayout.ColWidths.Length == 12 && LineupCadLayout.ImageFirstCol == 3 && LineupCadLayout.ImageLastColExcl == 9, "CAD sheet uses template 12-column A..L layout with D..I image area");
            var lefts = plan.Callouts.Where(c => c.Side == "left").ToList();
            var rights = plan.Callouts.Where(c => c.Side == "right").ToList();
            Assert(lefts.Count >= 6 && rights.Count >= 6, "points split to left and right columns");
            // 箭头方向严格为“从图指向单元格”：左栏箭头由图指向 C 列右缘（StartX > EndX, FlipH=true），右栏箭头由图指向 J 列左缘（StartX < EndX, FlipH=false）
            long leftEdgeX = LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageFirstCol);
            long rightEdgeX = LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageLastColExcl);
            Assert(lefts.Where(c => c.HasArrow).All(c => c.FlipH && c.StartX > c.EndX && c.EndX == leftEdgeX), "left arrows point from diagram to left cell C (FlipH=true, EndX=col D left)");
            Assert(rights.Where(c => c.HasArrow).All(c => !c.FlipH && c.StartX < c.EndX && c.EndX == rightEdgeX), "right arrows point from diagram to right cell J (FlipH=false, EndX=col J left)");
            Assert(lefts.First(c => c.Number == "OK170-Y1C01").BomRow == 3, "BOM row lookup linked into callout");
            // 验证左右侧箭头 Y 顺序单调不交叉
            for (int i = 1; i < lefts.Count; i++) Assert(lefts[i].ExcelRow > lefts[i - 1].ExcelRow, "left callouts strictly monotonic");
            for (int i = 1; i < rights.Count; i++) Assert(rights[i].ExcelRow > rights[i - 1].ExcelRow, "right callouts strictly monotonic");

            // 验证气缸与 H/W 磁开按簇成组（永不与相邻气缸磁开穿插）+ 居中区自动均衡左右栏
            var clusterPage = new LineupCadPage { Name = "成组均衡测试", Width = 1600, Height = 1000 };
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c1", Category = "气缸", Number = "ST10-Y1C01", State = "ok", X = 0.36, Y = 0.38 });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c1h", Category = "气缸传感器", Number = "ST10-Y1C01H", State = "ok", X = 0.36, Y = 0.365, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c1w", Category = "气缸传感器", Number = "ST10-Y1C01W", State = "ok", X = 0.36, Y = 0.395, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c2", Category = "气缸", Number = "ST10-Y1C02", State = "ok", X = 0.49, Y = 0.355 });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c2h", Category = "气缸传感器", Number = "ST10-Y1C02H", State = "ok", X = 0.49, Y = 0.340, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c2w", Category = "气缸传感器", Number = "ST10-Y1C02W", State = "ok", X = 0.49, Y = 0.370, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c3", Category = "气缸", Number = "ST10-Y1C03", State = "ok", X = 0.46, Y = 0.54 });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c3h", Category = "气缸传感器", Number = "ST10-Y1C03H", State = "ok", X = 0.46, Y = 0.525, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c3w", Category = "气缸传感器", Number = "ST10-Y1C03W", State = "ok", X = 0.46, Y = 0.555, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c4", Category = "气缸", Number = "ST10-Y1C04", State = "ok", X = 0.65, Y = 0.70 });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c4h", Category = "气缸传感器", Number = "ST10-Y1C04H", State = "ok", X = 0.65, Y = 0.685, Method = "3d-parent-cylinder" });
            clusterPage.Points.Add(new LineupLocationPoint { Id = "c4w", Category = "气缸传感器", Number = "ST10-Y1C04W", State = "ok", X = 0.65, Y = 0.715, Method = "3d-parent-cylinder" });
            var cPlan = LineupCadLayout.Solve(clusterPage, 1, null, null, null);
            var cLeft = cPlan.Callouts.Where(c => c.Side == "left").OrderBy(c => c.ExcelRow).ToList();
            var cRight = cPlan.Callouts.Where(c => c.Side == "right").OrderBy(c => c.ExcelRow).ToList();
            Assert(cLeft.Count == 6 && cRight.Count == 6, "center-zone balancing distributes 4 cylinder clusters evenly (6 left, 6 right)");
            Assert(cLeft[0].Number == "ST10-Y1C01H" && cLeft[1].Number == "ST10-Y1C01" && cLeft[2].Number == "ST10-Y1C01W", "C01 family stays contiguous (H/C/W) without interleaving");
            Assert(cRight[0].Number == "ST10-Y1C02H" && cRight[1].Number == "ST10-Y1C02" && cRight[2].Number == "ST10-Y1C02W", "C02 family balances cleanly to right side (H/C/W)");
        }

        static void TestXlsxExportAndRoundTrip() {
            string dir = Path.Combine(Path.GetTempPath(), "tg-lineup-xlsx-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string asmPath = Path.Combine(dir, "SK26.01-OK170-总装配.asm");
                string assets = LineupProject.CadAssetsDir(asmPath);
                Directory.CreateDirectory(assets);
                File.WriteAllBytes(Path.Combine(assets, "page-1.png"), TinyPng);
                File.WriteAllBytes(Path.Combine(assets, "page-2.png"), TinyPng);

                var p = new LineupProject {
                    AssemblyFile = asmPath,
                    ProjectCode = "SK26.01", StationCode = "OK170", LineCode = "L1",
                    Designer = "杨超", Editor = "苏英治", Revision = "V1.2"
                };
                LineupNumbering.SetIsland(p, "OK170", 1, "SS5Y7-20-05", "汇流排");
                LineupNumbering.SetIsland(p, "OK170", 2, "SS5Y5-10SDAN-09BS-C6", "阀岛");

                var c1 = new LineupRecord { Category = "气缸", Number = "OK170-Y1C01", Description = "阻挡气缸", Model = "CDQ2B50-20TZ", Brand = "SMC", Home = "伸出", Mounting = "水平安装", Mechanism = "上料抽屉", Connector = "M5-φ4", Notes = "进料段" };
                var c2 = new LineupRecord { Category = "气缸", Number = "OK170-Y1C02", Description = "顶升气缸", Model = "MBB100-200Z", Brand = "SMC", Home = "缩回", Mounting = "垂直朝上", Mechanism = "上料抽屉", Connector = "G1/8-φ6", Notes = "顶升段" };
                var c3 = new LineupRecord { Category = "气缸", Number = "OK170-Y2C01", Description = "夹紧气缸", Model = "MGPM32-30Z", Brand = "SMC", Home = "松开", Mounting = "水平安装", Mechanism = "隔热垫夹爪", Connector = "M5-φ4", Notes = "抓手" };
                p.Records.AddRange(new[] { c1, c2, c3 });
                LineupNumbering.GenerateValves(p, new[] { c1.Id, c2.Id, c3.Id });
                foreach (var v in p.Records.Where(r => r.Category == "阀片")) { v.Model = "SY5400-5UD1"; v.Brand = "SMC"; v.Address = "Y500SOLA/Y501SOLB"; v.Mechanism = v.Number.Contains("Y1") ? "上料抽屉" : "隔热垫夹爪"; }
                LineupNumbering.SensorPairs(p, new[] { c1.Id, c2.Id, c3.Id });
                foreach (var s in p.Records.Where(r => r.Category == "气缸传感器")) { s.Model = "D-M9PSAPC"; s.Brand = "SMC"; s.Connector = "M8/3针"; s.Address = "X200LS"; s.Mechanism = s.Number.Contains("Y1") ? "上料抽屉" : "隔热垫夹爪"; }
                p.Records.Add(new LineupRecord { Category = "普通传感器", Number = "SE01", Address = "X210PRS", Description = "托盘到位检测", Model = "WLG2-LD-DGJ03", Brand = "OMRON/欧姆龙", Home = "常闭", Connector = "M12/4针", Mechanism = "上料抽屉", Notes = "进料段" });
                p.Records.Add(new LineupRecord { Category = "其他电气件", Number = "E01", Address = "", Description = "RFID读写头", Model = "V680S_HMD63_EIP", Brand = "OMRON/欧姆龙", Connector = "M12/4针", Mechanism = "上料抽屉", Notes = "进料段" });

                p.CadPages.Add(new LineupCadPage {
                    Name = "总图", LineCode = "L1", ImageFile = "page-1.png", Width = 1600, Height = 1000,
                    Points = new List<LineupLocationPoint> {
                        new LineupLocationPoint { Id = c1.Id, Number = c1.Number, State = "ok", X = 0.25, Y = 0.30 },
                        new LineupLocationPoint { Id = c2.Id, Number = c2.Number, State = "ok", X = 0.72, Y = 0.55 },
                        new LineupLocationPoint { Id = "manual-1", Number = "SE01", State = "unresolved", Reason = "待点选" }
                    }
                });
                p.CadPages.Add(new LineupCadPage {
                    Name = "抓手", LineCode = "L1", ImageFile = "page-2.png", Width = 1600, Height = 1000,
                    Points = new List<LineupLocationPoint> {
                        new LineupLocationPoint { Id = c3.Id, Number = c3.Number, State = "ok", X = 0.40, Y = 0.60 },
                        new LineupLocationPoint { Id = p.Records.Single(x => x.Number == "E01").Id, Number = "E01", State = "ok", X = 0.80, Y = 0.25 }
                    }
                });

                // 1. 持久化 .lineup.xml 验证 CadPages + Island.Kind 不丢失
                string xmlFile = Path.ChangeExtension(asmPath, ".lineup.xml");
                p.Save(xmlFile);
                var reloadedProj = LineupProject.Load(xmlFile, asmPath);
                Assert(reloadedProj.CadPages.Count == 2 && reloadedProj.CadPages[0].Points.Count == 3, "CadPages persist through XML");
                Assert(reloadedProj.Islands.Single(i => i.Key == "OK170-Y1").Kind == "汇流排", "Island Kind persists through XML");

                // 2. 导出公司模板标准 11 列 .xlsx（默认）
                string xlsxPath = Path.Combine(dir, "SK26.01-OK170-line up.xlsx");
                var sum = LineupXlsxWriter.Write(xlsxPath, p, new LineupXlsxOptions { Export11Columns = true, IncludeCadPages = true });
                Assert(File.Exists(xlsxPath), "xlsx file written");
                Assert(sum.BomRows == p.Records.Count(r => LineupTableData.Categories.Contains(r.Category)), "all BOM rows written");
                Assert(sum.CadPages == 2 && sum.CadCallouts == 5 && sum.CadArrows == 4, "2 CAD pages, 5 callouts, 4 native red arrows written");
                Assert(sum.AuditErrors == 0 && sum.AuditWarnings == 1, "clean BOM + 1 intentionally unresolved CAD point => 0 errors, 1 warning");

                // 3. 校验 OpenXML 内部文件与公司模板 V3.0 样式完整性
                using (var zip = ZipFile.OpenRead(xlsxPath)) {
                    Assert(zip.GetEntry("xl/worksheets/sheet3.xml") != null, "BOM sheet present");
                    Assert(zip.GetEntry("xl/worksheets/sheet4.xml") != null, "CAD sheet present");
                    Assert(zip.GetEntry("xl/drawings/drawing1.xml") != null, "drawing1.xml present");
                    Assert(zip.GetEntry("xl/media/image1.png") != null && zip.GetEntry("xl/media/image2.png") != null, "both CAD PNG images embedded");

                    string stylesXml = ReadZipText(zip, "xl/styles.xml");
                    Assert(stylesXml.Contains("FFFFFF00") && stylesXml.Contains("FFF4B183") && stylesXml.Contains("FFBFBFBF") && stylesXml.Contains("FFE3E3E3"), "styles match company template palette (yellow/peach/gray)");

                    string logXml = ReadZipText(zip, "xl/worksheets/sheet1.xml");
                    Assert(logXml.Contains("A21:I23"), "changelog sheet has yellow remark block A21:I23");

                    string cfgXml = ReadZipText(zip, "xl/worksheets/sheet2.xml");
                    Assert(System.Text.RegularExpressions.Regex.IsMatch(cfgXml, @"mergeCell ref=""H\d+:H\d+"""), "config sheet vertically merges 机构 column H");

                    string bomXml = ReadZipText(zip, "xl/worksheets/sheet3.xml");
                    Assert(bomXml.Contains("autoFilter") && bomXml.Contains("xSplit=\"1\" ySplit=\"1\"") && bomXml.Contains("state=\"frozen\""), "BOM sheet has autoFilter and frozen row+col header");
                    Assert(System.Text.RegularExpressions.Regex.IsMatch(bomXml, @"mergeCell ref=""H\d+:H\d+"""), "valve island cells vertically merged on col H");
                    Assert(System.Text.RegularExpressions.Regex.IsMatch(bomXml, @"mergeCell ref=""J\d+:J\d+"""), "mechanism cells vertically merged on col J");

                    string cadXml = ReadZipText(zip, "xl/worksheets/sheet4.xml");
                    Assert(cadXml.Contains("showGridLines=\"0\""), "CAD sheet hides gridlines like template");
                    Assert(cadXml.Contains("D1:I1") && cadXml.Contains("E2:F2") && cadXml.Contains("H2:I2"), "CAD sheet uses template 12-col D..I yellow title merges");
                    Assert(cadXml.Contains("VLOOKUP(C") && cadXml.Contains("VLOOKUP(J") && cadXml.Contains("&amp;&quot;&quot;") && cadXml.Contains("t=\"str\""), "CAD sheet uses zero-safe VLOOKUP on C/J with t=str cached values");
                    Assert(cadXml.Contains("<rowBreaks"), "multi-page CAD sheet has print page breaks");

                    string signXml = ReadZipText(zip, "xl/worksheets/sheet5.xml");
                    Assert(signXml.Contains("B5:B11") && signXml.Contains("B60:B66") && signXml.Contains("r=\"66\""), "signoff sheet embeds full 64-item company checklist with B-col merges");

                    string drawXml = ReadZipText(zip, "xl/drawings/drawing1.xml");
                    int picCount = CountOccurrences(drawXml, "<xdr:pic>");
                    int arrowCount = CountOccurrences(drawXml, "<xdr:cxnSp>");
                    Assert(picCount == 2 && arrowCount == 4, "drawing1 has exact 2 pictures and 4 straightConnector1 red arrows");
                    Assert(drawXml.Contains("w=\"31750\"") && drawXml.Contains("srgbClr val=\"FF0000\"") && drawXml.Contains("headEnd type=\"none\"") && drawXml.Contains("tailEnd type=\"arrow\""), "arrows are 2.5pt red pointing from diagram (head=none) to cell (tail=arrow)");
                    Assert(CountOccurrences(drawXml, "flipH=\"1\"") == 2, "exact 2 left-side arrows have flipH=1 (pointing right-to-left into col C)");
                }

                // 4. 用 LineupXlsxReader 反向读回导出的 11 列 .xlsx，验证 BOM + 纵向合并阀岛 + 机构名称 + 抬头元数据无损还原
                var imported = LineupXlsxReader.Read(xlsxPath);
                Assert(imported.Records.Count == sum.BomRows, "XLSX reader round-trips exact BOM row count (" + imported.Records.Count + ")");
                Assert(imported.ProjectCode == "SK26.01" && imported.StationCode == "OK170" && imported.LineCode == "L1", "XLSX reader recovers CAD header metadata");
                Assert(imported.Islands.Any(i => i.Key == "OK170-Y1" && i.Kind == "汇流排" && i.Model == "SS5Y7-20-05"), "XLSX reader recovers vertically merged manifold");
                Assert(imported.Islands.Any(i => i.Key == "OK170-Y2" && i.Kind == "阀岛" && i.Model == "SS5Y5-10SDAN-09BS-C6"), "XLSX reader recovers island config");
                var impV2 = imported.Records.Single(r => r.Number == "OK170-Y1V02");
                Assert(impV2.Mounting.Contains("SS5Y7-20-05") && impV2.Mechanism == "上料抽屉", "vertical merge propagated to second valve row (Mounting + Mechanism)");
                var impC1 = imported.Records.Single(r => r.Number == "OK170-Y1C01");
                var impC2 = imported.Records.Single(r => r.Number == "OK170-Y1C02");
                Assert(impC1.Mechanism == "上料抽屉" && impC2.Mechanism == "上料抽屉" && impC1.Connector == "M5-φ4", "11-column template column order (I=Connector, J=Mechanism) round-trips losslessly");
                var impS1 = imported.Records.Single(r => r.Number == "OK170-Y1C01H");
                Assert(impS1.CylinderId == impC1.Id && impS1.Position == "H", "XLSX reader auto-reconstructed cylinder->sensor hierarchy");

                // 5. 也验证精简 10 列模式导出 + 回读
                string xlsx10 = Path.Combine(dir, "lineup-10col.xlsx");
                var sum10 = LineupXlsxWriter.Write(xlsx10, p, new LineupXlsxOptions { Export11Columns = false, IncludeCadPages = false });
                var imp10 = LineupXlsxReader.Read(xlsx10);
                Assert(imp10.Records.Count == sum10.BomRows, "10-column XLSX export & re-import round-trips cleanly");

                // 6. 验证可直接解析双语模板表头（含 SK编号No. / 型号\nModel number / 阀岛在 I 列）
                var tplGrid = new SortedDictionary<int, Dictionary<int, string>> {
                    { 1, new Dictionary<int, string> {
                        { 0, "SK编号No." }, { 1, "地址\nAddress" }, { 2, "功能参数\nFunctional parameters" },
                        { 3, "描述\nDescription" }, { 4, "型号\nModel number" }, { 5, "品牌\nBrands" },
                        { 6, "原位\nQriginal position" }, { 7, "安装方式\nMounting method" },
                        { 8, "传感器接口类型\nDetect interface type" }, { 9, "机构名称" }, { 10, "备注\nRemarks" }
                    } },
                    { 2, new Dictionary<int, string> { { 0, "CYLINDER LIST (Y*C**)  气缸列表" } } },
                    { 3, new Dictionary<int, string> { { 0, "110-Y1C01-1" }, { 3, "抽屉横移气缸1" }, { 4, "DGC-K-25-600" }, { 5, "FESTO" }, { 6, "缩回" }, { 7, "水平" }, { 8, "G1/8-φ6" }, { 9, "上料抽屉" } } },
                    { 4, new Dictionary<int, string> { { 0, "PNEUMATIC SOLENOID/VALVE LIST (Y*V**)  气动线圈/阀片列表" } } },
                    { 5, new Dictionary<int, string> { { 0, "110-Y1V01" }, { 3, "二位五通双电控" }, { 4, "VSVA-B-B52" }, { 5, "FESTO" }, { 8, "阀岛1\n51E-NDGS" }, { 9, "上料抽屉" } } }
                };
                var tplImp = LineupXlsxReader.ParseBomGrid(tplGrid, null, false);
                Assert(tplImp.Records.Count == 2 && tplImp.Records[0].Mechanism == "上料抽屉" && tplImp.Records[0].Connector == "G1/8-φ6", "parses bilingual company V3.0 template headers cleanly");
                Assert(tplImp.Islands.Any(i => i.Key == "110-Y1" && i.Kind == "阀岛" && i.Model == "51E-NDGS"), "recovers valve island even when template stores it in col I with newline");
            } finally {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static void TestRevisionChangelogAndBomDiff() {
            // 1. 版本号智能递增规则
            Assert(LineupRevision.NextVersion("") == "V1.0", "empty version -> V1.0");
            Assert(LineupRevision.NextVersion("V1") == "V1.1", "V1 -> V1.1");
            Assert(LineupRevision.NextVersion("V3.3") == "V3.4", "V3.3 -> V3.4");
            Assert(LineupRevision.NextVersion("v2.9") == "V2.10", "v2.9 -> V2.10");
            Assert(LineupRevision.NextVersion("Rev2") == "Rev3", "Rev2 -> Rev3");
            Assert(LineupRevision.NormalizeDateString("46167") == "2026/5/25", "Excel serial date converts to yyyy/M/d");

            // 2. 构造 V3.0 基准 -> 编辑为 V3.1（新增 1、修改 1、取消 1）
            string dir = Path.Combine(Path.GetTempPath(), "tg-lineup-rev-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string asmPath = Path.Combine(dir, "SK24.18-ST110-demo.asm");
                var p = new LineupProject {
                    AssemblyFile = asmPath,
                    ProjectCode = "SK24.18", StationCode = "ST110", LineCode = "L1",
                    Designer = "贾书博", Editor = "沈敬丞", Revision = "V3.0",
                    Export11Columns = true, MarkBomChanges = true
                };
                var cKeep = new LineupRecord { Category = "气缸", Number = "110-Y1C01", Description = "横移气缸1", Model = "DGC-25", Brand = "FESTO", Home = "缩回", Mounting = "水平", Mechanism = "上料抽屉" };
                var cDel = new LineupRecord { Category = "气缸", Number = "110-Y1C02", Description = "旧阻挡气缸", Model = "ADN-32", Brand = "FESTO", Home = "伸出", Mounting = "竖直", Mechanism = "上料抽屉" };
                p.Records.AddRange(new[] { cKeep, cDel });
                p.ChangeLogs.Add(new LineupChangeLog { Date = "2026/5/25", Version = "V3.0", ModelDate = "2026/5/25", Content = "接收初版数模", Designer = "贾书博", Editor = "沈敬丞" });
                p.Baseline = LineupRevision.CaptureSnapshot(p, "V3.0");
                p.LatestExported = p.Baseline.Copy();

                // 修改 cKeep 原位、删除 cDel、新增 cAdd 与 seAdd
                cKeep.Home = "伸出";
                p.Records.Remove(cDel);
                var cAdd = new LineupRecord { Category = "气缸", Number = "110-Y1C03", Description = "新增顶升气缸", Model = "DFM-20", Brand = "FESTO", Home = "缩回", Mounting = "竖直", Mechanism = "上料抽屉" };
                var seAdd = new LineupRecord { Category = "普通传感器", Number = "SE01", Description = "有料检测", Model = "GTB6", Brand = "SICK", Home = "常闭", Connector = "M12, 4针", Mechanism = "上料抽屉" };
                p.Records.AddRange(new[] { cAdd, seAdd });

                var diff = LineupRevision.CompareToBaseline(p);
                Assert(diff.HasBaseline && diff.BaselineVersion == "V3.0", "diff captures baseline V3.0");
                Assert(diff.Added.Count == 2 && diff.Modified.Count == 1 && diff.Removed.Count == 1, "diff detects 2 added, 1 modified, 1 removed");
                Assert(diff.Removed[0].Number == "110-Y1C02", "removed record identified cleanly");

                string draft = LineupRevision.DraftChangeSummary(diff);
                Assert(draft.Contains("110-Y1C03") && draft.Contains("SE01") && draft.Contains("110-Y1C01") && draft.Contains("缩回→伸出") && draft.Contains("110-Y1C02"), "auto-drafted summary lists all added, modified, and removed details");

                p.ChangeLogs.Add(new LineupChangeLog { Date = "2026/6/5", Version = "V3.1", Content = draft, Notes = "校核升版", Designer = "贾书博", Editor = "柳玲玉" });
                p.Revision = "V3.1";

                // 3. 验证 .lineup.xml 持久化 ChangeLogs + Baseline + LatestExported
                string xmlPath = Path.ChangeExtension(asmPath, ".lineup.xml");
                p.Save(xmlPath);
                var loaded = LineupProject.Load(xmlPath, asmPath);
                Assert(loaded.ChangeLogs.Count == 2 && loaded.ChangeLogs[1].Version == "V3.1", "ChangeLogs persist through XML");
                Assert(loaded.Baseline != null && loaded.Baseline.Version == "V3.0" && loaded.Baseline.Records.Count == 2, "Baseline persists through XML");

                // 4. 导出 V3.1 .xlsx，验证多版本更新日志 + BOM 新增红底 & 取消红底删除线
                string outXlsx = Path.Combine(dir, "SK24.18-ST110-V3.1.xlsx");
                var sum = LineupXlsxWriter.Write(outXlsx, loaded, new LineupXlsxOptions { Export11Columns = true, IncludeCadPages = false, MarkBomChanges = true });
                Assert(sum.ChangelogRows == 2 && sum.BomAddedRows == 2 && sum.BomRemovedRows == 1, "summary reports 2 changelog rows, 2 added, 1 removed");

                using (var zip = ZipFile.OpenRead(outXlsx)) {
                    string stylesXml = ReadZipText(zip, "xl/styles.xml");
                    Assert(stylesXml.Contains("FFFF0000") && stylesXml.Contains("<strike/>"), "styles define bright red fill and strikethrough font for BOM changes");

                    string bomXml = ReadZipText(zip, "xl/worksheets/sheet3.xml");
                    Assert(bomXml.Contains("s=\"72\"") && bomXml.Contains("s=\"75\""), "BOM sheet applies red-added (s72) and red-strikethrough-cancelled (s75) styles");
                }

                // 5. 反向导入刚导出的 V3.1 .xlsx：验证历史 2 条更新日志完整读回，且带删除线的取消项 110-Y1C02 不会复活成在用器件！
                var reImp = LineupXlsxReader.Read(outXlsx);
                Assert(reImp.ChangeLogs.Count == 2 && reImp.ChangeLogs[0].Version == "V3.0" && reImp.ChangeLogs[1].Version == "V3.1", "re-import recovers all 2 changelog rows");
                Assert(reImp.LatestRevision == "V3.1" && reImp.LatestEditor == "柳玲玉", "re-import recovers latest version and editor from changelog");
                Assert(reImp.Records.Count == 3 && !reImp.Records.Any(r => r.Number == "110-Y1C02"), "re-import skips struck-through cancelled row 110-Y1C02 so it does not resurrect");

                // 6. 验证超长版本历史（22 条版本）自动顺延备注合并区而不重叠
                for (int k = 2; k <= 21; k++) {
                    loaded.ChangeLogs.Add(new LineupChangeLog { Date = "2026/6/" + Math.Min(28, k), Version = "V3." + k, Content = "例行更新 #" + k });
                }
                string manyXlsx = Path.Combine(dir, "many-logs.xlsx");
                var sumMany = LineupXlsxWriter.Write(manyXlsx, loaded, new LineupXlsxOptions { Export11Columns = true, IncludeCadPages = false, MarkBomChanges = false });
                Assert(sumMany.ChangelogRows == 22, "exports all 22 changelog entries");
                using (var zip = ZipFile.OpenRead(manyXlsx)) {
                    string logXml = ReadZipText(zip, "xl/worksheets/sheet1.xml");
                    Assert(logXml.Contains("A27:I29"), "remark merge shifts dynamically below 22 log rows + 2 blank rows (A27:I29)");
                }
            } finally {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static void TestSharedGridParserAndSheetPickers() {
            Assert(LineupXlsxReader.PickBomSheetIndex(new[] { "LineUP更新日志", "LineUP第一版_配置表", " LineUP第二版_BOM ", "LineUP第三版_CAD" }) == 2, "picks BOM sheet by 第二版");
            Assert(LineupXlsxReader.PickBomSheetIndex(new[] { "说明", "Sheet_BOM", "其他" }) == 1, "falls back to BOM keyword");
            Assert(LineupXlsxReader.PickBomSheetIndex(new[] { "Sheet1", "Sheet2" }) == 0, "falls back to first sheet");
            Assert(LineupXlsxReader.PickCadSheetIndex(new[] { "LineUP第二版_BOM", "LineUP第三版_CAD (2)", "LineUP第三版_CAD" }) == 2, "picks main CAD sheet skipping (2) copy");

            var rawTsd = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 0, "%TSD-Header-###%encrypted" } } }
            };
            Assert(LineupXlsxReader.LooksLikeRawTsdGrid(rawTsd), "detects un-decrypted %TSD header text in grid");

            // 验证 OpenXML 与 COM 共用的 ParseBomGrid 纵向合并展开与空行跳过
            var grid = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 0, "编号" }, { 1, "地址" }, { 2, "品牌" }, { 3, "描述" }, { 4, "型号" }, { 5, "规格参数" }, { 6, "原位" }, { 7, "安装方式" }, { 8, "接口类型" }, { 9, "备注" } } },
                { 2, new Dictionary<int, string> { { 0, "CYLINDER LIST 气缸明细" } } },
                { 3, new Dictionary<int, string> { { 0, "OK170-Y1C01" }, { 2, "SMC" }, { 3, "阻挡气缸" }, { 4, "CDQ2B50-20TZ" }, { 6, "缩回" }, { 7, "水平安装" }, { 9, "进料段" } } },
                { 4, new Dictionary<int, string> { { 0, "PNEUMATIC SOLENOID/VALVE LIST 阀明细" } } },
                { 5, new Dictionary<int, string> { { 0, "OK170-Y1V01" }, { 2, "SMC" }, { 3, "两位五通" }, { 4, "SY5400-5UD1" }, { 7, "阀岛：SS5Y5-20-08" }, { 9, "进料段" } } },
                { 6, new Dictionary<int, string> { { 0, "OK170-Y1V02" }, { 2, "SMC" }, { 3, "两位五通" }, { 4, "SY5400-5UD1" } } }
            };
            var merges = new List<LineupCellMerge> {
                new LineupCellMerge { R1 = 5, C1 = 7, R2 = 7, C2 = 7 }, // 故意覆盖到不存在的第 7 行，验证不凭空造行
                new LineupCellMerge { R1 = 5, C1 = 9, R2 = 6, C2 = 9 }
            };
            var parsed = LineupXlsxReader.ParseBomGrid(grid, merges, false);
            Assert(!LineupXlsxReader.LooksLikeRawTsdGrid(grid), "normal BOM grid is not flagged as raw TSD");
            Assert(parsed.Records.Count == 3, "shared ParseBomGrid imports 3 rows and ignores empty merged row 7");
            var v2 = parsed.Records.Single(r => r.Number == "OK170-Y1V02");
            Assert(v2.Mounting == "阀岛：SS5Y5-20-08" && v2.Notes == "进料段", "shared ParseBomGrid propagates vertical merges on Mounting and Notes");
            Assert(parsed.Islands.Any(i => i.Key == "OK170-Y1" && i.Kind == "阀岛" && i.Model == "SS5Y5-20-08"), "shared ParseBomGrid infers island from merged cells");

            var cadGrid = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 4, "项目编号" }, { 5, "SK26.08" }, { 7, "工位号" }, { 8, "OK280" } } },
                { 2, new Dictionary<int, string> { { 4, "线体号" }, { 5, "L2" } } }
            };
            LineupXlsxReader.ApplyCadMetadataRows(cadGrid, parsed);
            Assert(parsed.ProjectCode == "SK26.08" && parsed.StationCode == "OK280" && parsed.LineCode == "L2", "shared ApplyCadMetadataRows extracts header fields");

            string oleFile = Path.Combine(Path.GetTempPath(), "tg-ole2-test-" + Guid.NewGuid().ToString("N") + ".xls");
            try {
                File.WriteAllBytes(oleFile, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
                Assert(LineupXlsxReader.IsOle2File(oleFile), "detects OLE2 compound document header (.xls)");
            } finally {
                try { File.Delete(oleFile); } catch { }
            }
        }

        // 真机 COM 联调测试：验证 Excel.Application、WPS KET.Application、旧版 .xls 读回及零僵尸进程泄漏
        public static void RunExcelComLive() {
            passed = 0;
            string dir = Path.Combine(Path.GetTempPath(), "tg-lineup-com-live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                var p = new LineupProject {
                    ProjectCode = "SK26.01", StationCode = "OK170", LineCode = "L1",
                    Designer = "杨超", Editor = "苏英治", Revision = "V1.2"
                };
                LineupNumbering.SetIsland(p, "OK170", 1, "SS5Y7-20-05", "汇流排");
                LineupNumbering.SetIsland(p, "OK170", 2, "SS5Y5-10SDAN-09BS-C6", "阀岛");
                var c1 = new LineupRecord { Category = "气缸", Number = "OK170-Y1C01", Description = "阻挡气缸", Model = "CDQ2B50-20TZ", Brand = "SMC", Home = "伸出", Mounting = "水平安装", Notes = "进料段" };
                var c2 = new LineupRecord { Category = "气缸", Number = "OK170-Y1C02", Description = "顶升气缸", Model = "MBB100-200Z", Brand = "SMC", Home = "缩回", Mounting = "垂直朝上", Notes = "顶升段" };
                var c3 = new LineupRecord { Category = "气缸", Number = "OK170-Y2C01", Description = "夹紧气缸", Model = "MGPM32-30Z", Brand = "SMC", Home = "松开", Mounting = "水平安装", Notes = "抓手" };
                p.Records.AddRange(new[] { c1, c2, c3 });
                LineupNumbering.GenerateValves(p, new[] { c1.Id, c2.Id, c3.Id });
                foreach (var v in p.Records.Where(r => r.Category == "阀片")) { v.Model = "SY5400-5UD1"; v.Brand = "SMC"; }
                LineupNumbering.SensorPairs(p, new[] { c1.Id, c2.Id, c3.Id });
                p.Records.Add(new LineupRecord { Category = "普通传感器", Number = "SE01", Description = "到位检测", Model = "WLG2-LD-DGJ03", Brand = "OMRON/欧姆龙", Connector = "M12/4针", Notes = "进料段" });
                p.Records.Add(new LineupRecord { Category = "其他电气件", Number = "E01", Description = "RFID读写头", Model = "V680S_HMD63_EIP", Brand = "OMRON/欧姆龙", Connector = "M12/4针", Notes = "进料段" });

                string xlsxPath = Path.Combine(dir, "SK26.01-OK170-com-test.xlsx");
                var sum = LineupXlsxWriter.Write(xlsxPath, p, new LineupXlsxOptions { Export11Columns = false, IncludeCadPages = true });

                int excelBefore = Process.GetProcessesByName("EXCEL").Length;
                int wpsBefore = Process.GetProcessesByName("et").Length;

                int enginesTested = 0;
                foreach (string progId in new[] { "Excel.Application", "KET.Application" }) {
                    if (Type.GetTypeFromProgID(progId) == null) continue;
                    enginesTested++;
                    var sw = Stopwatch.StartNew();
                    var imp = LineupExcelComReader.ReadWithProgId(xlsxPath, progId, false, false);
                    sw.Stop();
                    Console.WriteLine("COM [" + progId + "] read " + imp.Records.Count + " rows in " + sw.ElapsedMilliseconds + " ms");
                    Assert(imp.Records.Count == sum.BomRows, progId + " read exact row count (" + imp.Records.Count + ")");
                    Assert(imp.ProjectCode == "SK26.01" && imp.StationCode == "OK170" && imp.LineCode == "L1", progId + " recovered CAD header metadata");
                    Assert(imp.Islands.Any(i => i.Key == "OK170-Y1" && i.Kind == "汇流排" && i.Model == "SS5Y7-20-05"), progId + " recovered merged manifold Y1");
                    Assert(imp.Islands.Any(i => i.Key == "OK170-Y2" && i.Kind == "阀岛" && i.Model == "SS5Y5-10SDAN-09BS-C6"), progId + " recovered island Y2");
                    var v2 = imp.Records.Single(r => r.Number == "OK170-Y1V02");
                    Assert(v2.Mounting.Contains("SS5Y7-20-05"), progId + " propagated vertical merge to Y1V02");
                }
                Assert(enginesTested > 0, "at least one spreadsheet COM engine (Excel or WPS) tested live");

                // 另存一份真旧版 .xls (BIFF8, FileFormat=56) 验证 OLE2 路由自动导入 + ROT 已打开工作簿直连读取（含未保存编辑与只读打开）
                string xlsPath = Path.Combine(dir, "SK26.01-OK170-legacy.xls");
                if (SaveAsLegacyXls(xlsxPath, xlsPath)) {
                    Assert(LineupXlsxReader.IsOle2File(xlsPath), "generated legacy .xls has OLE2 header");
                    var impXls = LineupXlsxReader.Read(xlsPath);
                    Assert(impXls.Records.Count == sum.BomRows, "legacy .xls auto-routes through COM and reads exact rows");
                    Assert(impXls.Records.Single(r => r.Number == "OK170-Y1V02").Mounting.Contains("SS5Y7-20-05"), "legacy .xls preserves vertically merged manifold");
                    Console.WriteLine("COM legacy .xls read PASSED (" + impXls.Records.Count + " rows)");

                    if (Type.GetTypeFromProgID("Excel.Application") != null) {
                        RunLiveExcelOpenWorkbookReadTests(xlsxPath, xlsPath, sum.BomRows);
                    }
                }

                // 验证 COM 多页签探测跳过空白模板 BOM 页签（Sheet0=空BOM表头，Sheet1=真实清单）
                string emptyFirstXlsx = Path.Combine(dir, "empty-bom-first.xlsx");
                WriteEmptyFirstBomSheetXlsx(emptyFirstXlsx);
                foreach (string progId in new[] { "Excel.Application", "KET.Application" }) {
                    if (Type.GetTypeFromProgID(progId) == null) continue;
                    var impFallback = LineupExcelComReader.ReadWithProgId(emptyFirstXlsx, progId, true, false);
                    Assert(impFallback.Records.Count == 2 && impFallback.Records.Any(r => r.Number == "110-Y1C01"),
                        progId + " skips empty-header BOM sheet and falls back to populated sheet");
                }

                // 真机测试 Microsoft Excel 已打开工作簿（WasAlreadyOpen == true）直连嵌入 + 撤回 + 未保存用户编辑保留 + 后台 Excel 写入
                if (Type.GetTypeFromProgID("Excel.Application") != null) {
                    RunLiveExcelOpenAndClosedEmbedTests(dir);
                }

                // 稍等进程退出并验证无后台残留 Excel/WPS 进程（WPS 守护进程换新预热实例时最多需 1~2 秒）
                int excelAfter = Process.GetProcessesByName("EXCEL").Length;
                int wpsAfter = Process.GetProcessesByName("et").Length;
                for (int w = 0; w < 12 && (excelAfter > excelBefore || wpsAfter > wpsBefore); w++) {
                    Thread.Sleep(250);
                    excelAfter = Process.GetProcessesByName("EXCEL").Length;
                    wpsAfter = Process.GetProcessesByName("et").Length;
                }
                Console.WriteLine("Process check: EXCEL " + excelBefore + " -> " + excelAfter + ", et " + wpsBefore + " -> " + wpsAfter);
                Assert(excelAfter <= excelBefore, "no leaked EXCEL.EXE process");
                Assert(wpsAfter <= wpsBefore, "no leaked WPS et.exe process");
                Console.WriteLine("LineupExcelComLive PASSED " + passed);
            } finally {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static bool SaveAsLegacyXls(string xlsxPath, string xlsPath) {
            Type t = Type.GetTypeFromProgID("Excel.Application");
            if (t == null) return false;
            object app = null, wbs = null, wb = null;
            try {
                app = Activator.CreateInstance(t);
                t.InvokeMember("Visible", BindingFlags.SetProperty, null, app, new object[] { false });
                t.InvokeMember("DisplayAlerts", BindingFlags.SetProperty, null, app, new object[] { false });
                wbs = t.InvokeMember("Workbooks", BindingFlags.GetProperty, null, app, null);
                wb = wbs.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, wbs, new object[] { xlsxPath, 0, true });
                wb.GetType().InvokeMember("SaveAs", BindingFlags.InvokeMethod, null, wb, new object[] { xlsPath, 56 }); // xlExcel8
                wb.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, wb, new object[] { false });
                t.InvokeMember("Quit", BindingFlags.InvokeMethod, null, app, null);
                return File.Exists(xlsPath);
            } catch {
                return false;
            } finally {
                try { if (wb != null && Marshal.IsComObject(wb)) Marshal.FinalReleaseComObject(wb); } catch { }
                try { if (wbs != null && Marshal.IsComObject(wbs)) Marshal.FinalReleaseComObject(wbs); } catch { }
                try { if (app != null && Marshal.IsComObject(app)) Marshal.FinalReleaseComObject(app); } catch { }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetShortPathName(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);

        static string ToShortPathForTest(string path) {
            try {
                var sb = new StringBuilder(1024);
                uint len = GetShortPathName(path, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity) return sb.ToString();
            } catch { }
            return path;
        }

        static string DetectTrueEngineNameForTest(object app) {
            if (app == null) return "Excel";
            try {
                object hw = app.GetType().InvokeMember("Hwnd", BindingFlags.GetProperty, null, app, null);
                if (hw != null) {
                    IntPtr h = new IntPtr(Convert.ToInt64(hw));
                    if (h != IntPtr.Zero) {
                        int pid;
                        GetWindowThreadProcessId(h, out pid);
                        if (pid > 0) {
                            using (var pr = Process.GetProcessById(pid)) {
                                if (string.Equals(pr.ProcessName, "et", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(pr.ProcessName, "wps", StringComparison.OrdinalIgnoreCase)) {
                                    return "WPS 表格";
                                }
                                if (string.Equals(pr.ProcessName, "EXCEL", StringComparison.OrdinalIgnoreCase)) {
                                    return "Excel";
                                }
                            }
                        }
                    }
                }
            } catch { }
            try {
                string appPath = Convert.ToString(app.GetType().InvokeMember("Path", BindingFlags.GetProperty, null, app, null)) ?? "";
                if (appPath.IndexOf("WPS", StringComparison.OrdinalIgnoreCase) >= 0
                    || appPath.IndexOf("Kingsoft", StringComparison.OrdinalIgnoreCase) >= 0) {
                    return "WPS 表格";
                }
            } catch { }
            return "Excel";
        }

        // 验证步骤 ① 导入/同步在目标工作簿已打开时（含 .xls / 明文 .xlsx / WPS / 8.3短路径 / 只读打开）通过 ROT 直连读取：
        // 1) 能直接读到内存中未保存的实时编辑内容（含明文 .xlsx 未保存修改，而干净保存的 .xlsx 仍走 OpenXML 快通道）；
        // 2) 通过真实 PID 进程名准确区分 WPS 表格 (et.exe) 与 Microsoft Excel (EXCEL.EXE)，不被 WPS 伪造的 Application.Name 误导；
        // 3) 绝不额外拉起隐藏进程，绝不破坏原打开窗口的 RCW，且兼容 8.3 短路径与只读打开。
        static void RunLiveExcelOpenWorkbookReadTests(string xlsxPath, string xlsPath, int expectedRows) {
            Type xlType = Type.GetTypeFromProgID("Excel.Application");
            if (xlType == null) return;

            // A) .xls 可读写打开 + 未保存实时编辑 + 8.3 短路径 ROT 读取
            object xl = null, wbs = null, wb = null, sheets = null, bomSh = null;
            try {
                xl = Activator.CreateInstance(xlType);
                xlType.InvokeMember("Visible", BindingFlags.SetProperty, null, xl, new object[] { false });
                xlType.InvokeMember("DisplayAlerts", BindingFlags.SetProperty, null, xl, new object[] { false });
                string expectedEng = DetectTrueEngineNameForTest(xl);
                wbs = xlType.InvokeMember("Workbooks", BindingFlags.GetProperty, null, xl, null);
                wb = wbs.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, wbs, new object[] { xlsPath, 0, false });

                // 找到 BOM 页签并直接修改 OK170-Y1C01 的描述（不保存磁盘），证明步骤①读的是打开窗口实时内存而非磁盘副本
                sheets = wb.GetType().InvokeMember("Worksheets", BindingFlags.GetProperty, null, wb, null);
                int shCount = Convert.ToInt32(sheets.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, sheets, null));
                string editedCellAddr = "";
                for (int si = 1; si <= shCount && editedCellAddr.Length == 0; si++) {
                    object sh = sheets.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, sheets, new object[] { si });
                    string nm = Convert.ToString(sh.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, sh, null)) ?? "";
                    if (nm.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("第二版", StringComparison.OrdinalIgnoreCase) >= 0) {
                        bomSh = sh;
                        for (int r = 1; r <= 30; r++) {
                            object cA = bomSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, bomSh, new object[] { "A" + r });
                            string aVal = Convert.ToString(cA.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cA, null)) ?? "";
                            Marshal.ReleaseComObject(cA);
                            if (string.Equals(aVal.Trim(), "OK170-Y1C01", StringComparison.OrdinalIgnoreCase)) {
                                editedCellAddr = "D" + r;
                                object cD = bomSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, bomSh, new object[] { editedCellAddr });
                                cD.GetType().InvokeMember("Value2", BindingFlags.SetProperty, null, cD, new object[] { "阻挡气缸_ROT未保存实时编辑" });
                                Marshal.ReleaseComObject(cD);
                                break;
                            }
                        }
                    } else {
                        Marshal.ReleaseComObject(sh);
                    }
                }
                Assert(editedCellAddr.Length > 0 && bomSh != null, "located OK170-Y1C01 row in open .xls workbook for unsaved edit");

                int excelWithOpen = Process.GetProcessesByName("EXCEL").Length;
                int wpsWithOpen = Process.GetProcessesByName("et").Length;

                List<string> mergedDups;
                var liveImp = LineupXlsxReader.ReadForWorkflow(xlsPath, out mergedDups);
                int excelAfterRead = Process.GetProcessesByName("EXCEL").Length;
                int wpsAfterRead = Process.GetProcessesByName("et").Length;

                Assert(LineupExcelComReader.LastReadWasAlreadyOpenForTest, "Step 1 COM read attaches to open .xls via ROT (LastReadWasAlreadyOpen=true)");
                Assert(LineupExcelComReader.LastReadEngineNameForTest == expectedEng,
                    "Step 1 COM ROT read reports true host engine=" + expectedEng + " (got " + LineupExcelComReader.LastReadEngineNameForTest + ")");
                Assert(liveImp.Records.Count == expectedRows, "Step 1 COM ROT read returns exact BOM row count (" + liveImp.Records.Count + ")");
                var liveC1 = liveImp.Records.Single(r => r.Number == "OK170-Y1C01");
                Assert(liveC1.Description == "阻挡气缸_ROT未保存实时编辑", "Step 1 COM ROT read captures live unsaved edit from open memory (got: " + liveC1.Description + ")");
                Assert(excelAfterRead == excelWithOpen, "Step 1 COM ROT read spawns zero extra EXCEL.EXE processes (" + excelWithOpen + "->" + excelAfterRead + ")");
                Assert(wpsAfterRead <= wpsWithOpen, "Step 1 COM ROT read spawns zero extra WPS et.exe processes (" + wpsWithOpen + "->" + wpsAfterRead + ")");

                // 8.3 短路径同样精准命中已打开工作簿
                string shortXls = ToShortPathForTest(xlsPath);
                var shortImp = LineupXlsxReader.ReadForWorkflow(shortXls, out mergedDups);
                Assert(LineupExcelComReader.LastReadWasAlreadyOpenForTest && shortImp.Records.Single(r => r.Number == "OK170-Y1C01").Description == "阻挡气缸_ROT未保存实时编辑",
                    "Step 1 COM ROT read matches 8.3 short path to open workbook");

                // 确认读取完成后，原打开的 RCW 完好无损（未被 FinalReleaseComObject 摧毁）
                object verifyCell = bomSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, bomSh, new object[] { editedCellAddr });
                string stillThere = Convert.ToString(verifyCell.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, verifyCell, null)) ?? "";
                Marshal.ReleaseComObject(verifyCell);
                Assert(stillThere == "阻挡气缸_ROT未保存实时编辑", "open workbook RCW remains intact after Step 1 ROT read");
                Console.WriteLine("COM Step 1 open .xls (unsaved live edit + 8.3 short path, engine=" + expectedEng + ") ROT read PASSED");
            } finally {
                if (bomSh != null) { try { Marshal.ReleaseComObject(bomSh); } catch { } }
                if (sheets != null) { try { Marshal.ReleaseComObject(sheets); } catch { } }
                if (wb != null) { try { wb.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, wb, new object[] { false }); } catch { } try { Marshal.FinalReleaseComObject(wb); } catch { } }
                if (wbs != null) { try { Marshal.FinalReleaseComObject(wbs); } catch { } }
                if (xl != null) { try { xlType.InvokeMember("Quit", BindingFlags.InvokeMethod, null, xl, null); } catch { } try { Marshal.FinalReleaseComObject(xl); } catch { } }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            // B) 只读打开的 .xls 工作簿同样允许步骤 ① 通过 ROT 直连只读导入
            object xlRo = null, wbsRo = null, wbRo = null;
            try {
                xlRo = Activator.CreateInstance(xlType);
                xlType.InvokeMember("Visible", BindingFlags.SetProperty, null, xlRo, new object[] { false });
                xlType.InvokeMember("DisplayAlerts", BindingFlags.SetProperty, null, xlRo, new object[] { false });
                string expectedRoEng = DetectTrueEngineNameForTest(xlRo);
                wbsRo = xlType.InvokeMember("Workbooks", BindingFlags.GetProperty, null, xlRo, null);
                wbRo = wbsRo.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, wbsRo, new object[] { xlsPath, 0, true });

                int excelBeforeRo = Process.GetProcessesByName("EXCEL").Length;
                int wpsBeforeRo = Process.GetProcessesByName("et").Length;
                var roImp = LineupXlsxReader.Read(xlsPath);
                int excelAfterRo = Process.GetProcessesByName("EXCEL").Length;
                int wpsAfterRo = Process.GetProcessesByName("et").Length;
                Assert(LineupExcelComReader.LastReadWasAlreadyOpenForTest && LineupExcelComReader.LastReadEngineNameForTest == expectedRoEng,
                    "Step 1 COM ROT read supports ReadOnly open workbook (engine=" + expectedRoEng + ")");
                Assert(roImp.Records.Count == expectedRows && excelAfterRo == excelBeforeRo && wpsAfterRo <= wpsBeforeRo,
                    "Step 1 ReadOnly open ROT read returns exact rows without spawning extra processes");
                Console.WriteLine("COM Step 1 open ReadOnly ROT read PASSED");
            } finally {
                if (wbRo != null) { try { wbRo.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, wbRo, new object[] { false }); } catch { } try { Marshal.FinalReleaseComObject(wbRo); } catch { } }
                if (wbsRo != null) { try { Marshal.FinalReleaseComObject(wbsRo); } catch { } }
                if (xlRo != null) { try { xlType.InvokeMember("Quit", BindingFlags.InvokeMethod, null, xlRo, null); } catch { } try { Marshal.FinalReleaseComObject(xlRo); } catch { } }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            // C) 明文 .xlsx 打开态：干净未改（Saved=true）仍走毫秒级 OpenXML 快通道；一旦有未保存编辑（Saved=false）自动经 ROT 读实时内存
            object xlX = null, wbsX = null, wbX = null, sheetsX = null, bomShX = null;
            try {
                xlX = Activator.CreateInstance(xlType);
                xlType.InvokeMember("Visible", BindingFlags.SetProperty, null, xlX, new object[] { false });
                xlType.InvokeMember("DisplayAlerts", BindingFlags.SetProperty, null, xlX, new object[] { false });
                string expectedXEng = DetectTrueEngineNameForTest(xlX);
                wbsX = xlType.InvokeMember("Workbooks", BindingFlags.GetProperty, null, xlX, null);
                wbX = wbsX.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, wbsX, new object[] { xlsxPath, 0, false });

                List<string> mergedClean;
                var cleanImp = LineupXlsxReader.ReadForWorkflow(xlsxPath, out mergedClean);
                Assert(!LineupExcelComReader.LastReadWasAlreadyOpenForTest && cleanImp.Records.Count == expectedRows,
                    "clean saved open plaintext .xlsx stays on fast OpenXML path");

                sheetsX = wbX.GetType().InvokeMember("Worksheets", BindingFlags.GetProperty, null, wbX, null);
                int shCount = Convert.ToInt32(sheetsX.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, sheetsX, null));
                string dirtyAddr = "";
                for (int si = 1; si <= shCount && dirtyAddr.Length == 0; si++) {
                    object sh = sheetsX.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, sheetsX, new object[] { si });
                    string nm = Convert.ToString(sh.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, sh, null)) ?? "";
                    if (nm.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("第二版", StringComparison.OrdinalIgnoreCase) >= 0) {
                        bomShX = sh;
                        for (int r = 1; r <= 30; r++) {
                            object cA = bomShX.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, bomShX, new object[] { "A" + r });
                            string aVal = Convert.ToString(cA.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cA, null)) ?? "";
                            Marshal.ReleaseComObject(cA);
                            if (string.Equals(aVal.Trim(), "OK170-Y1C01", StringComparison.OrdinalIgnoreCase)) {
                                dirtyAddr = "D" + r;
                                object cD = bomShX.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, bomShX, new object[] { dirtyAddr });
                                cD.GetType().InvokeMember("Value2", BindingFlags.SetProperty, null, cD, new object[] { "阻挡气缸_XLSX未保存编辑" });
                                Marshal.ReleaseComObject(cD);
                                break;
                            }
                        }
                    } else {
                        Marshal.ReleaseComObject(sh);
                    }
                }
                Assert(dirtyAddr.Length > 0, "located OK170-Y1C01 in open plaintext .xlsx for unsaved edit test");

                int xlPreDirty = Process.GetProcessesByName("EXCEL").Length;
                int wpsPreDirty = Process.GetProcessesByName("et").Length;
                List<string> mergedDirty;
                var dirtyImp = LineupXlsxReader.ReadForWorkflow(xlsxPath, out mergedDirty);
                int xlPostDirty = Process.GetProcessesByName("EXCEL").Length;
                int wpsPostDirty = Process.GetProcessesByName("et").Length;

                Assert(LineupExcelComReader.LastReadWasAlreadyOpenForTest && LineupExcelComReader.LastReadEngineNameForTest == expectedXEng,
                    "Step 1 dirty open plaintext .xlsx attaches via ROT with true engine=" + expectedXEng);
                Assert(dirtyImp.Records.Single(r => r.Number == "OK170-Y1C01").Description == "阻挡气缸_XLSX未保存编辑",
                    "Step 1 dirty open plaintext .xlsx reads live unsaved edit from memory");
                Assert(xlPostDirty == xlPreDirty && wpsPostDirty <= wpsPreDirty,
                    "Step 1 dirty open plaintext .xlsx spawns zero extra processes");
                Console.WriteLine("COM Step 1 open plaintext .xlsx (clean fast-path + dirty live ROT read) PASSED");
            } finally {
                if (bomShX != null) { try { Marshal.ReleaseComObject(bomShX); } catch { } }
                if (sheetsX != null) { try { Marshal.ReleaseComObject(sheetsX); } catch { } }
                if (wbX != null) { try { wbX.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, wbX, new object[] { false }); } catch { } try { Marshal.FinalReleaseComObject(wbX); } catch { } }
                if (wbsX != null) { try { Marshal.FinalReleaseComObject(wbsX); } catch { } }
                if (xlX != null) { try { xlType.InvokeMember("Quit", BindingFlags.InvokeMethod, null, xlX, null); } catch { } try { Marshal.FinalReleaseComObject(xlX); } catch { } }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            // D) 直接通过 WPS (KET.Application) 打开 .xls 并做未保存修改，验证步骤 ① 直连 WPS 且准确识别为「WPS 表格」
            Type ketType = Type.GetTypeFromProgID("KET.Application");
            if (ketType != null) {
                object ket = null, ketWbs = null, ketWb = null, ketSheets = null, ketBomSh = null;
                int ketInitWbs = -1;
                try {
                    ket = Activator.CreateInstance(ketType);
                    ketWbs = ketType.InvokeMember("Workbooks", BindingFlags.GetProperty, null, ket, null);
                    ketInitWbs = Convert.ToInt32(ketWbs.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, ketWbs, null));
                    if (ketInitWbs == 0) {
                        try { ketType.InvokeMember("Visible", BindingFlags.SetProperty, null, ket, new object[] { false }); } catch { }
                        try { ketType.InvokeMember("DisplayAlerts", BindingFlags.SetProperty, null, ket, new object[] { false }); } catch { }
                    }
                    ketWb = ketWbs.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, ketWbs, new object[] { xlsPath, 0, false });
                    ketSheets = ketWb.GetType().InvokeMember("Worksheets", BindingFlags.GetProperty, null, ketWb, null);
                    int cnt = Convert.ToInt32(ketSheets.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, ketSheets, null));
                    string editAddr = "";
                    for (int si = 1; si <= cnt && editAddr.Length == 0; si++) {
                        object sh = ketSheets.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, ketSheets, new object[] { si });
                        string nm = Convert.ToString(sh.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, sh, null)) ?? "";
                        if (nm.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("第二版", StringComparison.OrdinalIgnoreCase) >= 0) {
                            ketBomSh = sh;
                            for (int r = 1; r <= 30; r++) {
                                object cA = ketBomSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, ketBomSh, new object[] { "A" + r });
                                string aVal = Convert.ToString(cA.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cA, null)) ?? "";
                                Marshal.ReleaseComObject(cA);
                                if (string.Equals(aVal.Trim(), "OK170-Y1C01", StringComparison.OrdinalIgnoreCase)) {
                                    editAddr = "D" + r;
                                    object cD = ketBomSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, ketBomSh, new object[] { editAddr });
                                    cD.GetType().InvokeMember("Value2", BindingFlags.SetProperty, null, cD, new object[] { "阻挡气缸_WPS窗口未保存编辑" });
                                    Marshal.ReleaseComObject(cD);
                                    break;
                                }
                            }
                        } else {
                            Marshal.ReleaseComObject(sh);
                        }
                    }
                    Assert(editAddr.Length > 0, "located OK170-Y1C01 in open WPS KET.Application .xls workbook");
                    int xlPreWps = Process.GetProcessesByName("EXCEL").Length;
                    List<string> mergedWps;
                    var wpsImp = LineupXlsxReader.ReadForWorkflow(xlsPath, out mergedWps);
                    int xlPostWps = Process.GetProcessesByName("EXCEL").Length;
                    Assert(LineupExcelComReader.LastReadWasAlreadyOpenForTest && LineupExcelComReader.LastReadEngineNameForTest == "WPS 表格",
                        "Step 1 open WPS KET.Application ROT read identifies WPS 表格 accurately (got " + LineupExcelComReader.LastReadEngineNameForTest + ")");
                    Assert(wpsImp.Records.Single(r => r.Number == "OK170-Y1C01").Description == "阻挡气缸_WPS窗口未保存编辑",
                        "Step 1 open WPS ROT read captures live unsaved edit");
                    Assert(xlPostWps == xlPreWps, "Step 1 open WPS ROT read spawns zero EXCEL.EXE processes");
                    Console.WriteLine("COM Step 1 open WPS KET.Application (.xls unsaved live edit) ROT read PASSED");
                } finally {
                    if (ketBomSh != null) { try { Marshal.ReleaseComObject(ketBomSh); } catch { } }
                    if (ketSheets != null) { try { Marshal.ReleaseComObject(ketSheets); } catch { } }
                    if (ketWb != null) { try { ketWb.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, ketWb, new object[] { false }); } catch { } try { Marshal.ReleaseComObject(ketWb); } catch { } }
                    if (ketWbs != null) { try { Marshal.ReleaseComObject(ketWbs); } catch { } }
                    if (ket != null) {
                        if (ketInitWbs == 0) { try { ketType.InvokeMember("Quit", BindingFlags.InvokeMethod, null, ket, null); } catch { } }
                        try { Marshal.ReleaseComObject(ket); } catch { }
                    }
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
            }
        }

        static void RunLiveExcelOpenAndClosedEmbedTests(string dir) {
            string pngPath = Path.Combine(dir, "excel-embed-shot.png");
            File.WriteAllBytes(pngPath, SamplePng16x10);

            string v3Template = @"d:\Antigravity工作文件夹\天工CAD插件\lineup模板\SKXX-ST110-隔热垫上线-lineup 公司内部模版-V3.0-20260610.xlsm";
            string targetPath = Path.Combine(dir, File.Exists(v3Template) ? "v3-excel-live.xlsm" : "custom-excel-live.xlsx");
            bool usingV3 = File.Exists(v3Template);
            if (usingV3) File.Copy(v3Template, targetPath, true);
            else WriteCustomTwoSheetXlsx(targetPath);

            var proj = new LineupProject { ProjectCode = "SK24.18", StationCode = "ST110", LineCode = "L1" };
            var rKnown = new LineupRecord { Category = "气缸", Number = usingV3 ? "110-Y1C01-1" : "110-Y1C01", Description = usingV3 ? "抽屉上层横移气缸1" : "夹爪气缸", Address = "Q10.0" };
            var rCustom = new LineupRecord { Category = "其他电气件", Number = "CUSTOM-NEW-99", Description = "现场新增急停盒", Address = "I99.0" };
            proj.Records.AddRange(new[] { rKnown, rCustom });
            proj.CadPages.Add(new LineupCadPage {
                Name = "Excel实机直连页", ImageFile = pngPath, Width = 640, Height = 400,
                Points = new List<LineupLocationPoint> {
                    new LineupLocationPoint { Id = rKnown.Id, Number = rKnown.Number, Description = rKnown.Description, State = "ok", X = 0.28, Y = 0.38 },
                    new LineupLocationPoint { Id = rCustom.Id, Number = rCustom.Number, Description = rCustom.Description, State = "ok", X = 0.74, Y = 0.56 }
                }
            });

            // 1. 打开目标工作簿（即使 WPS 劫持 Excel.Application，也必须经 ROT 文件 Moniker 直连并准确识别真实宿主进程，支持 8.3 短路径！）
            Type xlType = Type.GetTypeFromProgID("Excel.Application");
            string expectedOpenEngine = "Excel";
            object xl = null, wbs = null, wb = null, sh1 = null, cadSh = null;
            try {
                xl = Activator.CreateInstance(xlType);
                xlType.InvokeMember("Visible", BindingFlags.SetProperty, null, xl, new object[] { false });
                xlType.InvokeMember("DisplayAlerts", BindingFlags.SetProperty, null, xl, new object[] { false });
                expectedOpenEngine = DetectTrueEngineNameForTest(xl);
                wbs = xlType.InvokeMember("Workbooks", BindingFlags.GetProperty, null, xl, null);
                wb = wbs.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, wbs, new object[] { targetPath, 0, false });
                object sheets = wb.GetType().InvokeMember("Worksheets", BindingFlags.GetProperty, null, wb, null);
                sh1 = sheets.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, sheets, new object[] { 1 });
                object sentinelCell = sh1.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, sh1, new object[] { "Z99" });
                sentinelCell.GetType().InvokeMember("Value2", BindingFlags.SetProperty, null, sentinelCell, new object[] { "USER_UNSAVED_SENTINEL" });
                Marshal.ReleaseComObject(sentinelCell);

                int shapesBefore = 0;
                if (usingV3) {
                    cadSh = sheets.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, sheets, new object[] { "LineUP第三版_CAD" });
                    object shps = cadSh.GetType().InvokeMember("Shapes", BindingFlags.GetProperty, null, cadSh, null);
                    shapesBefore = Convert.ToInt32(shps.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, shps, null));
                    Marshal.ReleaseComObject(shps);
                }
                Marshal.ReleaseComObject(sheets);

                var res = LineupExcelComWriter.EmbedCadPages(new LineupEmbedRequest {
                    WorkbookPath = ToShortPathForTest(targetPath),
                    Project = proj,
                    SkipExistingNumbersInTarget = false
                });
                Assert(res.WasAlreadyOpen && !res.SavedToDisk, "open workbook attaches via ROT even via 8.3 short path (WasAlreadyOpen=true, SavedToDisk=false)");
                Assert(res.EngineName == expectedOpenEngine, "open workbook reports true EngineName=" + expectedOpenEngine + " (got " + res.EngineName + ")");
                Assert(res.CalloutsWritten == 2 && res.ArrowsWritten == 2, "open embed writes 2 callouts and 2 arrows");

                // 验证：未保存编辑完好、已知 BOM 编号用公式联动、非 BOM 自定义编号写静态描述/地址而非空白 VLOOKUP
                object sCheck = sh1.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, sh1, new object[] { "Z99" });
                string sentinelAfter = Convert.ToString(sCheck.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, sCheck, null));
                Marshal.ReleaseComObject(sCheck);
                Assert(sentinelAfter == "USER_UNSAVED_SENTINEL", "open Excel embed preserves user unsaved edit on Sheet1");

                if (cadSh == null) {
                    object shs2 = wb.GetType().InvokeMember("Worksheets", BindingFlags.GetProperty, null, wb, null);
                    cadSh = shs2.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, shs2, new object[] { res.SheetName });
                    Marshal.ReleaseComObject(shs2);
                }
                bool sawKnownFormula = false, sawCustomLiteral = false;
                for (int r = res.Batch.StartRow + 3; r <= res.Batch.EndRow; r++) {
                    object cC = cadSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, cadSh, new object[] { "C" + r });
                    string cVal = Convert.ToString(cC.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cC, null)) ?? "";
                    string cForm = Convert.ToString(cC.GetType().InvokeMember("Formula", BindingFlags.GetProperty, null, cC, null)) ?? "";
                    Marshal.ReleaseComObject(cC);
                    if (cVal == rKnown.Number) {
                        object cA = cadSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, cadSh, new object[] { "A" + r });
                        string aVal = Convert.ToString(cA.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cA, null)) ?? "";
                        Marshal.ReleaseComObject(cA);
                        sawKnownFormula = cForm.StartsWith("=") && aVal.Contains(rKnown.Description);
                    }
                    object cJ = cadSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, cadSh, new object[] { "J" + r });
                    string jVal = Convert.ToString(cJ.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cJ, null)) ?? "";
                    Marshal.ReleaseComObject(cJ);
                    if (jVal == rCustom.Number) {
                        object cL = cadSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, cadSh, new object[] { "L" + r });
                        string lVal = Convert.ToString(cL.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cL, null)) ?? "";
                        object cK = cadSh.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, cadSh, new object[] { "K" + r });
                        string kVal = Convert.ToString(cK.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, cK, null)) ?? "";
                        Marshal.ReleaseComObject(cL);
                        Marshal.ReleaseComObject(cK);
                        sawCustomLiteral = lVal == "现场新增急停盒" && kVal == "I99.0";
                    }
                }
                Assert(sawKnownFormula, "open Excel known BOM SK uses direct ref + VLOOKUP evaluating to description");
                Assert(sawCustomLiteral, "open Excel non-BOM custom SK writes literal description & IO (not blank VLOOKUP)");

                // 仍在打开状态下撤回，验证精准清除形状与行且仍保留未保存编辑
                var rb = LineupExcelComWriter.RollbackBatch(res.Batch);
                Assert(rb.WasAlreadyOpen && !rb.SavedToDisk && rb.DeletedRows >= 41 && rb.DeletedShapes >= 3,
                    "open Excel RollbackBatch removes embedded rows & shapes without force-saving");
                if (usingV3) {
                    object shpsAfter = cadSh.GetType().InvokeMember("Shapes", BindingFlags.GetProperty, null, cadSh, null);
                    int shapesNow = Convert.ToInt32(shpsAfter.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, shpsAfter, null));
                    Marshal.ReleaseComObject(shpsAfter);
                    Assert(shapesNow == shapesBefore, "open Excel rollback restores exact shape count (" + shapesNow + "==" + shapesBefore + ")");
                }
                object sCheck2 = sh1.GetType().InvokeMember("Range", BindingFlags.GetProperty, null, sh1, new object[] { "Z99" });
                string sentinelAfterRb = Convert.ToString(sCheck2.GetType().InvokeMember("Value2", BindingFlags.GetProperty, null, sCheck2, null));
                Marshal.ReleaseComObject(sCheck2);
                Assert(sentinelAfterRb == "USER_UNSAVED_SENTINEL", "open Excel rollback keeps user unsaved edit intact");
                Console.WriteLine("COM open Microsoft Excel embed + rollback PASSED");
            } finally {
                if (cadSh != null) { try { Marshal.ReleaseComObject(cadSh); } catch { } }
                if (sh1 != null) { try { Marshal.ReleaseComObject(sh1); } catch { } }
                if (wb != null) { try { wb.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, wb, new object[] { false }); } catch { } try { Marshal.FinalReleaseComObject(wb); } catch { } }
                if (wbs != null) { try { Marshal.FinalReleaseComObject(wbs); } catch { } }
                if (xl != null) { try { xlType.InvokeMember("Quit", BindingFlags.InvokeMethod, null, xl, null); } catch { } try { Marshal.FinalReleaseComObject(xl); } catch { } }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            // 2. 强制用 Microsoft Excel 后台写入已关闭的 V3.0 .xlsm 副本 + 校验 vbaProject.bin 完好 + 撤回
            string closedCopy = Path.Combine(dir, usingV3 ? "v3-excel-closed.xlsm" : "custom-excel-closed.xlsx");
            if (usingV3) File.Copy(v3Template, closedCopy, true);
            else WriteCustomTwoSheetXlsx(closedCopy);
            string prevForce = LineupExcelComWriter.ForceProgIdForTest;
            LineupExcelComWriter.ForceProgIdForTest = "Excel.Application";
            try {
                var closedRes = LineupExcelComWriter.EmbedCadPages(new LineupEmbedRequest {
                    WorkbookPath = closedCopy,
                    Project = proj,
                    SkipExistingNumbersInTarget = false
                });
                Assert(!closedRes.WasAlreadyOpen && closedRes.SavedToDisk && closedRes.EngineName == expectedOpenEngine,
                    "closed embed writes and saves via Excel.Application reporting true engine=" + expectedOpenEngine + " (got " + closedRes.EngineName + ")");
                Assert(closedRes.CalloutsWritten == 2 && closedRes.ArrowsWritten == 2, "closed Excel embed writes 2 callouts and 2 arrows");
                if (usingV3) {
                    using (var z = ZipFile.OpenRead(closedCopy)) {
                        Assert(z.GetEntry("xl/vbaProject.bin") != null, "closed Excel .xlsm embed preserves vbaProject.bin macros");
                    }
                }
                var closedRb = LineupExcelComWriter.RollbackBatch(closedRes.Batch);
                Assert(!closedRb.WasAlreadyOpen && closedRb.SavedToDisk && closedRb.DeletedRows >= 41 && closedRb.DeletedShapes >= 3,
                    "closed Excel RollbackBatch deletes rows & shapes and saves cleanly");
                Console.WriteLine("COM closed Microsoft Excel embed + rollback PASSED");
            } finally {
                LineupExcelComWriter.ForceProgIdForTest = prevForce;
            }
        }

        static void WriteEmptyFirstBomSheetXlsx(string path) {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create)) {
                WriteZipEntry(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                    + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                    + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                    + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                    + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                    + "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                    + "</Types>");
                WriteZipEntry(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                    + "</Relationships>");
                WriteZipEntry(zip, "xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
                    + "<sheets><sheet name=\"BOM模板\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"实际器件清单\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>");
                WriteZipEntry(zip, "xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                    + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>"
                    + "</Relationships>");
                WriteZipEntry(zip, "xl/worksheets/sheet1.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                    + "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>SK编号</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>名称/描述</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>型号</t></is></c></row>"
                    + "</sheetData></worksheet>");
                WriteZipEntry(zip, "xl/worksheets/sheet2.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                    + "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>No.</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>SK编号</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>Description\n描述</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>Model\n型号</t></is></c></row>"
                    + "<row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>1</t></is></c><c r=\"B2\" t=\"inlineStr\"><is><t>110-Y1C01</t></is></c><c r=\"C2\" t=\"inlineStr\"><is><t>夹爪气缸</t></is></c><c r=\"D2\" t=\"inlineStr\"><is><t>CDQ2B32</t></is></c></row>"
                    + "<row r=\"3\"><c r=\"A3\" t=\"inlineStr\"><is><t>2</t></is></c><c r=\"B3\" t=\"inlineStr\"><is><t>SE01</t></is></c><c r=\"C3\" t=\"inlineStr\"><is><t>到位光电</t></is></c><c r=\"D3\" t=\"inlineStr\"><is><t>E3Z-T61</t></is></c></row>"
                    + "</sheetData></worksheet>");
            }
        }

        static void TestTsdEncryptedDetection() {
            string fake = Path.Combine(Path.GetTempPath(), "tg-tsd-fake-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try {
                File.WriteAllBytes(fake, Encoding.ASCII.GetBytes("%TSD-Header-###%encrypted-payload"));
                Assert(LineupXlsxReader.IsTsdEncrypted(fake), "detects %TSD-Header% magic bytes");
                bool caught = false;
                try { LineupXlsxReader.Read(fake); }
                catch (InvalidDataException ex) { caught = ex.Message.Contains("透明加密"); }
                Assert(caught, "truncated TSD encrypted file throws friendly guidance error immediately");

                // 再验证关闭 COM 通道时，常规长度的 %TSD 文件也给出友好透明加密引导提示
                byte[] padded = new byte[512];
                byte[] hdr = Encoding.ASCII.GetBytes("%TSD-Header-###%");
                Array.Copy(hdr, padded, hdr.Length);
                File.WriteAllBytes(fake, padded);
                bool prevCom = LineupXlsxReader.EnableComFallback;
                LineupXlsxReader.EnableComFallback = false;
                try {
                    bool caughtNoCom = false;
                    try { LineupXlsxReader.Read(fake); }
                    catch (InvalidDataException ex) { caughtNoCom = ex.Message.Contains("透明加密"); }
                    Assert(caughtNoCom, "TSD file without COM fallback throws friendly guidance error");
                } finally {
                    LineupXlsxReader.EnableComFallback = prevCom;
                }
            } finally {
                try { File.Delete(fake); } catch { }
            }
        }

        static void TestSingleRowHeightEstimation() {
            var p = new LineupProject { ProjectCode = "SK26.01", StationCode = "OK100", Revision = "A" };
            LineupNumbering.SetIsland(p, "OK100", 1, "EX260-SPR1-X8-超长总线阀岛带IO通讯及多协议扩展模块完整型号描述验证文本", "阀岛");
            p.Records.Add(new LineupRecord {
                Id = "v1", Category = "阀片", Number = "OK100-Y1V01",
                Description = "二位五通单控电磁阀", Model = "SY5120-5LZD-01", Brand = "SMC"
            });
            // 2 行同阀岛阀片（应合并，首行不撑高单行到超长） vs 1 行超长机构名称（无纵向合并，必须撑高）
            LineupNumbering.SetIsland(p, "OK100", 2, "SS5Y5-42P-04D", "汇流排");
            p.Records.Add(new LineupRecord {
                Id = "v2a", Category = "阀片", Number = "OK100-Y2V01",
                Description = "二位五通", Model = "SY5120", Brand = "SMC"
            });
            p.Records.Add(new LineupRecord {
                Id = "v2b", Category = "阀片", Number = "OK100-Y2V02",
                Description = "二位五通", Model = "SY5120", Brand = "SMC"
            });
            p.Records.Add(new LineupRecord {
                Id = "cy1", Category = "气缸", Number = "OK100-Y1C01",
                Description = "顶升气缸", Model = "CDQ2B32", Brand = "SMC",
                Mechanism = "上料机械手夹紧定位及伺服旋转顶升工位执行机构总成超长文本自动行高测试"
            });

            string outXlsx = Path.Combine(Path.GetTempPath(), "tg-rowht-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try {
                LineupXlsxWriter.Write(outXlsx, p, new LineupXlsxOptions { IncludeCadPages = false, Export11Columns = true });
                using (var zip = ZipFile.OpenRead(outXlsx)) {
                    var sstDoc = new XmlDocument();
                    sstDoc.LoadXml(ReadZipText(zip, "xl/sharedStrings.xml"));
                    var sstNsm = new XmlNamespaceManager(sstDoc.NameTable);
                    sstNsm.AddNamespace("s", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                    var sst = new List<string>();
                    foreach (XmlElement si in sstDoc.SelectNodes("//s:si", sstNsm)) sst.Add(si.InnerText ?? "");

                    string bomXml = ReadZipText(zip, "xl/worksheets/sheet3.xml");
                    var doc = new XmlDocument();
                    doc.LoadXml(bomXml);
                    var nsm = new XmlNamespaceManager(doc.NameTable);
                    nsm.AddNamespace("s", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");

                    double singleValveHt = 0;
                    double mergedValveHeadHt = 0;
                    double singleMechCyHt = 0;
                    foreach (XmlElement rowEl in doc.SelectNodes("//s:sheetData/s:row", nsm)) {
                        string rowText = "";
                        foreach (XmlElement cell in rowEl.SelectNodes("s:c", nsm)) {
                            string t = cell.GetAttribute("t");
                            var vNode = cell.SelectSingleNode("s:v", nsm);
                            if (vNode == null) continue;
                            if (t == "s") {
                                int siIdx;
                                if (int.TryParse(vNode.InnerText, out siIdx) && siIdx >= 0 && siIdx < sst.Count)
                                    rowText += sst[siIdx] + " ";
                            } else {
                                rowText += vNode.InnerText + " ";
                            }
                        }
                        double ht;
                        double.TryParse(rowEl.GetAttribute("ht"), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out ht);
                        if (rowText.Contains("OK100-Y1V01")) singleValveHt = ht;
                        if (rowText.Contains("OK100-Y2V01")) mergedValveHeadHt = ht;
                        if (rowText.Contains("OK100-Y1C01")) singleMechCyHt = ht;
                    }
                    Assert(singleValveHt > 30.0, "unmerged single valve row estimates tall island model height (" + singleValveHt + ")");
                    Assert(mergedValveHeadHt <= 35.0, "merged multi-row valve head skips inflating single row (" + mergedValveHeadHt + ")");
                    Assert(singleMechCyHt > 24.0, "unmerged single cylinder row estimates wrapped mechanism text height (" + singleMechCyHt + ")");
                }
            } finally {
                try { File.Delete(outXlsx); } catch { }
            }
        }

        static void TestImportSyncAndPersistence() {
            string dir = Path.Combine(Path.GetTempPath(), "tg-lineup-sync-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string asmPath = Path.Combine(dir, "SK26-OP10.asm");
                string srcXlsx = Path.Combine(dir, "OP10-Lineup.xlsm");
                var p = new LineupProject { AssemblyFile = asmPath };

                // 1. 首次导入建立记录 + 记住原表路径
                var firstBatch = new LineupImport { ProjectCode = "SK26", StationCode = "OP10", LineCode = "L1" };
                firstBatch.Records.Add(new LineupRecord { Category = "气缸", Number = "OP10-Y1C01", Description = "夹紧气缸(旧)", Model = "CDQ2B32-20Z", Brand = "SMC" });
                firstBatch.Records.Add(new LineupRecord { Category = "气缸", Number = "OP10-Y1C02", Description = "已取消气缸", Model = "CDQ2B20-10Z", Brand = "SMC" });
                firstBatch.Records.Add(new LineupRecord { Category = "气缸传感器", Number = "OP10-Y1C01H", Description = "原位", Model = "D-M9B", Brand = "SMC", Connector = "M8/3针" });
                var r1 = LineupWorkflowOps.SyncImport(p, firstBatch, srcXlsx);
                Assert(r1.WasEmptyProject && r1.AddedCount == 3 && r1.UpdatedCount == 0 && r1.RemovedCount == 0, "first import adds 3 records");
                Assert(string.Equals(p.SourceWorkbookPath, Path.GetFullPath(srcXlsx), StringComparison.OrdinalIgnoreCase), "source workbook path remembered");

                // 模拟用户在插件里绑定了 3D 模型并画好了位置图箭头
                var cyl1 = p.Records.Single(x => x.Number == "OP10-Y1C01");
                string origId = cyl1.Id;
                cyl1.ReferenceKey = "REF-KEY-C01";
                cyl1.SourceFile = @"C:\Parts\CDQ2B32-20Z.par";
                cyl1.InstancePath = new[] { "夹紧模块", "CDQ2B32-20Z:1" };
                var cyl2 = p.Records.Single(x => x.Number == "OP10-Y1C02");
                p.CadPages.Add(new LineupCadPage {
                    Name = "夹紧机构", ImageFile = "p1.png", Width = 1600, Height = 1000,
                    Points = new List<LineupLocationPoint> {
                        new LineupLocationPoint { Id = cyl1.Id, Number = cyl1.Number, State = "ok", X = 0.33, Y = 0.44, Side = "left", Tag = "1JB" },
                        new LineupLocationPoint { Id = cyl2.Id, Number = cyl2.Number, State = "ok", X = 0.77, Y = 0.55 }
                    }
                });

                // 2. 二次导入同步：改了 C01 名称与型号、删了 C02、新增了 SE01
                var secondBatch = new LineupImport { ProjectCode = "SK26", StationCode = "OP10", LineCode = "L1" };
                secondBatch.Records.Add(new LineupRecord { Category = "气缸", Number = "OP10-Y1C01", Description = "定位夹紧气缸(新)", Model = "MGPM32-30Z", Brand = "SMC" });
                secondBatch.Records.Add(new LineupRecord { Category = "气缸传感器", Number = "OP10-Y1C01H", Description = "原位", Model = "D-M9B", Brand = "SMC", Connector = "M8/3针" });
                secondBatch.Records.Add(new LineupRecord { Category = "普通传感器", Number = "SE01", Description = "到位检测", Model = "E2B-M12", Brand = "OMRON", Connector = "M12/4针" });
                var r2 = LineupWorkflowOps.SyncImport(p, secondBatch, srcXlsx);
                Assert(!r2.WasEmptyProject && r2.UpdatedCount == 2 && r2.AddedCount == 1 && r2.RemovedCount == 1, "re-import syncs updated/added/removed counts");
                Assert(r2.Preserved3DCount == 1 && r2.PreservedCadPointsCount == 1, "re-import preserves 3D binding and surviving CAD point");

                var cyl1After = p.Records.Single(x => x.Number == "OP10-Y1C01");
                Assert(cyl1After.Id == origId && cyl1After.Description == "定位夹紧气缸(新)" && cyl1After.Model == "MGPM32-30Z", "matching record keeps Id and gets latest Excel fields");
                Assert(cyl1After.ReferenceKey == "REF-KEY-C01" && cyl1After.InstancePath.Length == 2, "3D binding preserved across sync");
                Assert(!p.Records.Any(x => x.Number == "OP10-Y1C02"), "deleted record removed on sync");
                Assert(p.CadPages[0].Points.Count == 1 && p.CadPages[0].Points[0].Id == origId
                    && Math.Abs(p.CadPages[0].Points[0].X - 0.33) < 1e-6 && p.CadPages[0].Points[0].Tag == "1JB",
                    "CAD page retains surviving arrow coordinates and strips removed record");

                // 3. 验证 SourceWorkbookPath 与 LastEmbedBatch 经 XML 持久化与深拷贝完整保留
                p.LastEmbedBatch = new LineupEmbedBatch {
                    WorkbookPath = srcXlsx, SheetName = "LineUP第三版_CAD", BatchTag = "TG_CAD_20261212_abcd",
                    StartRow = 42, EndRow = 82, ReplacedBlankTemplate = false,
                    EmbeddedPageNames = new List<string> { "夹紧机构" }, EmbeddedAt = "2026-12-12 13:00:00"
                };
                string xmlPath = Path.ChangeExtension(asmPath, ".lineup.xml");
                p.Save(xmlPath);
                var loaded = LineupProject.Load(xmlPath, asmPath);
                Assert(loaded.SourceWorkbookPath == p.SourceWorkbookPath, "SourceWorkbookPath persists via XML");
                Assert(loaded.LastEmbedBatch != null && loaded.LastEmbedBatch.BatchTag == "TG_CAD_20261212_abcd"
                    && loaded.LastEmbedBatch.StartRow == 42 && loaded.LastEmbedBatch.EndRow == 82
                    && loaded.LastEmbedBatch.EmbeddedPageNames.Count == 1, "LastEmbedBatch persists via XML");
            } finally {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static void TestRecordLabelsAndParentCylinderDisplay() {
            var p = new LineupProject();
            var cyl = new LineupRecord { Category = "气缸", Number = "OK170-Y1C01", Description = "定位夹紧气缸", Model = "MGPM20-30Z" };
            var senBare = new LineupRecord { Category = "气缸传感器", Number = "OK170-Y1C01H", Description = "原位", Model = "D-M9B", CylinderId = cyl.Id };
            var senFull = new LineupRecord { Category = "气缸传感器", Number = "OK170-Y1C01W", Description = "定位夹紧气缸工作位", Model = "D-M9B", CylinderId = cyl.Id };
            var gen = new LineupRecord { Category = "普通传感器", Number = "SE01", Description = "托盘到位", Model = "E3Z-T81" };
            p.Records.AddRange(new[] { cyl, senBare, senFull, gen });

            Assert(LineupWorkflowOps.FormatRecordLabel(p, cyl) == "OK170-Y1C01 · 定位夹紧气缸 · MGPM20-30Z", "cylinder label formats number + desc + model");
            Assert(LineupWorkflowOps.FormatRecordLabel(p, senBare) == "OK170-Y1C01H · 原位 · 气缸：定位夹紧气缸 / MGPM20-30Z", "bare cylinder sensor label includes parent cylinder desc & model");
            Assert(LineupWorkflowOps.FormatRecordLabel(p, senFull) == "OK170-Y1C01W · 定位夹紧气缸工作位 · 气缸：MGPM20-30Z", "cylinder sensor label avoids repeating cylinder desc already inside sensor desc");
            Assert(LineupWorkflowOps.FormatParentDisplay(p, senBare) == "OK170-Y1C01 · 定位夹紧气缸 · MGPM20-30Z", "parent display for sensor includes cylinder number + desc + model");
            Assert(LineupWorkflowOps.FormatPointSecondary(p, senBare, null) == "原位 · 气缸：定位夹紧气缸 / MGPM20-30Z", "CAD point secondary line shows parent cylinder info");
            Assert(LineupWorkflowOps.FormatRecordLabel(p, gen) == "SE01 · 托盘到位 · E3Z-T81", "general sensor label shows number + desc + model");
        }

        static void TestCrossPageDeduplicationAndAudit() {
            var p = new LineupProject();
            var c1 = new LineupRecord { Category = "气缸", Number = "OP10-Y1C01", Description = "阻挡气缸", Model = "CDQ2B32-20Z" };
            var c2 = new LineupRecord { Category = "气缸", Number = "OP10-Y1C02", Description = "顶升气缸", Model = "MGPM40-50Z" };
            var se1 = new LineupRecord { Category = "普通传感器", Number = "SE01", Description = "到位光电", Model = "E3Z-D61" };
            p.Records.AddRange(new[] { c1, c2, se1 });

            p.CadPages.Add(new LineupCadPage {
                Name = "整站总图",
                Points = new List<LineupLocationPoint> {
                    new LineupLocationPoint { Id = c1.Id, Number = c1.Number, State = "ok", X = 0.2, Y = 0.3 },
                    new LineupLocationPoint { Id = c2.Id, Number = c2.Number, State = "unresolved" },
                    new LineupLocationPoint { Id = se1.Id, Number = se1.Number, State = "ok", X = 0.8, Y = 0.4 }
                }
            });
            p.CadPages.Add(new LineupCadPage {
                Name = "局部放大图",
                Points = new List<LineupLocationPoint> {
                    new LineupLocationPoint { Id = c1.Id, Number = c1.Number, State = "ok", X = 0.5, Y = 0.5 },
                    new LineupLocationPoint { Id = c2.Id, Number = c2.Number, State = "ok", X = 0.6, Y = 0.6 },
                    new LineupLocationPoint { Id = se1.Id, Number = se1.Number, State = "unresolved" }
                }
            });

            var dups = LineupWorkflowOps.FindCrossPageDuplicates(p);
            Assert(dups.Count == 3, "detects all 3 cross-page duplicate numbers");
            Assert(dups.Single(g => g.Number == "OP10-Y1C01").RecommendedKeepPageIndex == 1, "both located => recommends later detail page");
            Assert(dups.Single(g => g.Number == "OP10-Y1C02").RecommendedKeepPageIndex == 1, "located on page 1 beats unresolved on page 0");
            Assert(dups.Single(g => g.Number == "SE01").RecommendedKeepPageIndex == 0, "located on page 0 beats unresolved on page 1");

            // 审核引擎也能检出跨页重复
            var auditBefore = LineupAudit.Run(p);
            Assert(auditBefore.Issues.Count(i => i.RuleCode == "CAD_DUP") == 3, "LineupAudit flags 3 cross-page CAD_DUP warnings before dedupe");

            // 应用推荐去重
            var keepMap = dups.ToDictionary(g => g.Number, g => g.RecommendedKeepPageIndex, StringComparer.OrdinalIgnoreCase);
            int removed = LineupWorkflowOps.ApplyDeduplication(p, keepMap);
            Assert(removed == 3, "deduplication removes 3 duplicate points");
            Assert(p.CadPages[0].Points.Count == 1 && p.CadPages[0].Points[0].Number == "SE01", "page 0 retains only SE01");
            Assert(p.CadPages[1].Points.Count == 2 && p.CadPages[1].Points.Any(pt => pt.Number == "OP10-Y1C01") && p.CadPages[1].Points.Any(pt => pt.Number == "OP10-Y1C02"), "page 1 retains C01 and C02");

            var auditAfter = LineupAudit.Run(p);
            Assert(!auditAfter.Issues.Any(i => i.RuleCode == "CAD_DUP"), "zero CAD_DUP issues after deduplication");
        }

        static void TestDynamicBomFormulasAndExistingFilter() {
            var bomRef = new LineupBomSheetRef {
                SheetName = "LineUP第二版_BOM",
                NumCol1 = 1, AddrCol1 = 2, DescCol1 = 4,
                RowByNumber = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) {
                    { "OK170-Y1C01", 5 }
                }
            };
            bool isF;
            string f1 = LineupWorkflowOps.BuildCadNumberFormula(bomRef, "OK170-Y1C01", out isF);
            Assert(isF && f1 == "='LineUP第二版_BOM'!A5", "known BOM number produces template direct ref formula");
            string f2 = LineupWorkflowOps.BuildCadNumberFormula(bomRef, "CUSTOM-99", out isF);
            Assert(!isF && f2 == "CUSTOM-99", "missing BOM number falls back to literal text");

            string vDesc = LineupWorkflowOps.BuildCadVlookupFormula(bomRef, "C4", bomRef.DescCol1, "");
            Assert(vDesc == "=IF(C4=\"\",\"\",IFERROR(VLOOKUP(C4,'LineUP第二版_BOM'!$A:$D,4,0)&\"\",\"\"))", "standard VLOOKUP formula matches company template");
            string vTag = LineupWorkflowOps.BuildCadVlookupFormula(bomRef, "J4", bomRef.DescCol1, " [1JB]");
            Assert(vTag.EndsWith("&\" [1JB]\")"), "VLOOKUP appends tag suffix");

            // 自定义表：地址列位于编号列左侧时自动改用 INDEX/MATCH
            var shiftedRef = new LineupBomSheetRef { SheetName = "BOM's Sheet", NumCol1 = 3, AddrCol1 = 2, DescCol1 = 5 };
            string idxFormula = LineupWorkflowOps.BuildCadVlookupFormula(shiftedRef, "C4", shiftedRef.AddrCol1, "");
            Assert(idxFormula.Contains("INDEX('BOM''s Sheet'!$B:$B,MATCH(C4,'BOM''s Sheet'!$C:$C,0))"), "left-of-key column falls back to escaped INDEX/MATCH");

            // 原表旧页已标编号静默过滤
            var page = new LineupCadPage {
                Name = "测试页",
                Points = new List<LineupLocationPoint> {
                    new LineupLocationPoint { Id = "1", Number = "OK170-Y1C01", State = "ok", X = 0.2, Y = 0.3 },
                    new LineupLocationPoint { Id = "2", Number = "OK170-Y1C02", State = "ok", X = 0.7, Y = 0.6 }
                }
            };
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OK170-Y1C01" };
            List<string> skipped;
            var filtered = LineupWorkflowOps.FilterPageForExistingNumbers(page, null, existing, out skipped);
            Assert(skipped.Count == 1 && skipped[0] == "OK170-Y1C01", "reports silently skipped existing number");
            Assert(filtered.Points.Count == 1 && filtered.Points[0].Number == "OK170-Y1C02", "retains only new un-annotated number");
        }

        static void TestChineseSectionAndFlatBomImport() {
            // 1. 纯中文分区标题（无英文 CYLINDER LIST / VALVE LIST 等）也能正确识别各分区
            var cnGrid = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 0, "编号" }, { 1, "描述" }, { 2, "型号" }, { 3, "机构名称" } } },
                { 2, new Dictionary<int, string> { { 0, "气缸清单" } } },
                { 3, new Dictionary<int, string> { { 0, "ST10-Y1C01" }, { 1, "夹紧气缸" }, { 2, "CDQ2B32-20Z" }, { 3, "上料夹爪" } } },
                { 4, new Dictionary<int, string> { { 0, "电磁阀清单" } } },
                { 5, new Dictionary<int, string> { { 0, "ST10-Y1V01" }, { 1, "两位五通阀" }, { 2, "SY5120" }, { 3, "上料夹爪" } } },
                { 6, new Dictionary<int, string> { { 0, "传感器清单" } } },
                { 7, new Dictionary<int, string> { { 0, "SE01" }, { 1, "到位检测" }, { 2, "E3Z-T61" }, { 3, "上料夹爪" } } },
                { 8, new Dictionary<int, string> { { 0, "其他电气件" } } },
                { 9, new Dictionary<int, string> { { 0, "E01" }, { 1, "视觉相机" }, { 2, "IV3-G500CA" }, { 3, "检测台" } } }
            };
            var cnRes = LineupXlsxReader.ParseBomGrid(cnGrid, new List<LineupCellMerge>(), false);
            Assert(cnRes.Records.Count == 4, "Chinese-only section headers import all 4 records");
            Assert(cnRes.Records[0].Category == "气缸" && cnRes.Records[0].Mechanism == "上料夹爪", "Chinese section assigns 气缸 and 机构名称");
            Assert(cnRes.Records[1].Category == "阀片", "Chinese section assigns 阀片");
            Assert(cnRes.Records[2].Category == "普通传感器", "Chinese section assigns 普通传感器");
            Assert(cnRes.Records[3].Category == "其他电气件", "Chinese section assigns 其他电气件");

            // 2. 扁平精简 BOM（无任何分区标题行，仅 编号 + 描述 + 型号）按编号/描述自动推断分类
            var flatGrid = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 0, "SK编号" }, { 1, "名称/描述" }, { 2, "型号" } } },
                { 2, new Dictionary<int, string> { { 0, "ST20-Y1C01" }, { 1, "顶升气缸" }, { 2, "MGPM25-50Z" } } },
                { 3, new Dictionary<int, string> { { 0, "ST20-Y1C01H" }, { 1, "原位磁开" }, { 2, "D-M9B" } } },
                { 4, new Dictionary<int, string> { { 0, "ST20-Y1V01" }, { 1, "电磁阀" }, { 2, "SY5120" } } },
                { 5, new Dictionary<int, string> { { 0, "SE05" }, { 1, "托盘到位光电" }, { 2, "EE-SX674" } } },
                { 6, new Dictionary<int, string> { { 0, "E02" }, { 1, "伺服电机" }, { 2, "HF-KP43" } } }
            };
            var flatRes = LineupXlsxReader.ParseBomGrid(flatGrid, new List<LineupCellMerge>(), false);
            Assert(flatRes.Records.Count == 5, "flat BOM without section headers imports all 5 records");
            Assert(flatRes.Records[0].Category == "气缸", "flat BOM infers 气缸 from Y1C01");
            Assert(flatRes.Records[1].Category == "气缸传感器", "flat BOM infers 气缸传感器 from Y1C01H");
            Assert(flatRes.Records[2].Category == "阀片", "flat BOM infers 阀片 from Y1V01");
            Assert(flatRes.Records[3].Category == "普通传感器", "flat BOM infers 普通传感器 from SE05");
            Assert(flatRes.Records[4].Category == "其他电气件", "flat BOM infers 其他电气件 from E02");
        }

        static void TestMechanismGroupingChildSensorsAndAutoMatch() {
            var p = new LineupProject();
            var c1 = new LineupRecord { Category = "气缸", Number = "ST110-Y1C01", Description = "夹爪气缸", Model = "MHZL2-20D", Mechanism = "隔热垫夹爪", ReferenceKey = "K_BOUND" };
            var c1h = new LineupRecord { Category = "气缸传感器", Number = "ST110-Y1C01H", Description = "原位", Model = "D-M9B", Mechanism = "隔热垫夹爪", CylinderId = c1.Id };
            var c1w = new LineupRecord { Category = "气缸传感器", Number = "ST110-Y1C01W", Description = "工作位", Model = "D-M9B", Mechanism = "隔热垫夹爪" }; // 故意不填 CylinderId 测试按编号前缀反查
            var c2 = new LineupRecord { Category = "气缸", Number = "ST110-Y1C02", Description = "压装气缸", Model = "CDQ2B40-30DZ", Mechanism = "压装机构" };
            var c3 = new LineupRecord { Category = "气缸", Number = "ST110-Y1C03", Description = "辅助缸A", Model = "MGPM20-20Z", Mechanism = "二次定位台" };
            var c4 = new LineupRecord { Category = "气缸", Number = "ST110-Y1C04", Description = "辅助缸B", Model = "MGPM20-20Z", Mechanism = "二次定位台" };
            var se1 = new LineupRecord { Category = "普通传感器", Number = "SE01", Description = "到位光电", Model = "E3Z-T61", Mechanism = "压装机构" };
            var placeholder = new LineupRecord { Category = "阀片", Number = "", Description = "先导阀，默认配置", Mechanism = "压装机构" };
            p.Records.AddRange(new[] { c1, c1h, c1w, c2, c3, c4, se1, placeholder });

            Assert(!LineupWorkflowOps.IsMarkableRecord(placeholder, true), "unnumbered placeholder row is excluded from markable records");
            Assert(LineupWorkflowOps.IsPrimaryMarkable(c1) && !LineupWorkflowOps.IsPrimaryMarkable(c1h), "IsPrimaryMarkable keeps cylinders and defers H/W sensors");

            var mechs = LineupWorkflowOps.ListMechanisms(p);
            Assert(mechs.Count == 3, "ListMechanisms groups records into 3 mechanisms");
            var mClamp = mechs.Single(m => m.Name == "隔热垫夹爪");
            Assert(mClamp.TotalCount == 3 && mClamp.PrimaryTotalCount == 1 && mClamp.PrimaryBoundCount == 1, "mechanism stat tracks primary vs total and bound counts");

            // 选中 c1 + se1，自动扩展出 c1h 和 c1w（包括未填 CylinderId 的 c1w）
            var expanded = LineupWorkflowOps.ExpandWithChildSensors(p, new[] { c1.Id, se1.Id });
            Assert(expanded.Count == 4 && expanded.Contains(c1.Id) && expanded.Contains(c1h.Id) && expanded.Contains(c1w.Id) && expanded.Contains(se1.Id),
                "ExpandWithChildSensors appends both CylinderId-linked and number-prefix-linked H/W sensors");

            // 智能 3D 自动匹配：唯一匹配默认勾选，同型号多件默认不勾选，已用 key 跳过
            var scanned = new List<LineupScanStub> {
                new LineupScanStub { ReferenceKey = "K_BOUND", Category = "气缸", Model = "MHZL2-20D", Mechanism = "隔热垫夹爪", DisplayPath = "夹爪/MHZL2-20D:1" },
                new LineupScanStub { ReferenceKey = "K_C2", Category = "气缸", Model = "CDQ2B40-30DZ(0_0)", Mechanism = "压装机构_子装", DisplayPath = "压装/CDQ2B40:1" },
                new LineupScanStub { ReferenceKey = "K_SE1", Category = "普通传感器", Model = "E3Z_T61", Mechanism = "", DisplayPath = "顶层/E3Z_T61:1" },
                new LineupScanStub { ReferenceKey = "K_C3", Category = "气缸", Model = "MGPM20-20Z", Mechanism = "二次定位台", DisplayPath = "定位台/MGPM20:1" },
                new LineupScanStub { ReferenceKey = "K_C4", Category = "气缸", Model = "MGPM20-20Z", Mechanism = "二次定位台", DisplayPath = "定位台/MGPM20:2" }
            };
            var sug = LineupWorkflowOps.MatchScannedCandidatesToRecords(p, scanned);
            Assert(!sug.Any(s => s.Candidate.ReferenceKey == "K_BOUND"), "already bound CAD ReferenceKey is excluded from suggestions");
            var sgC2 = sug.Single(s => s.Record.Id == c2.Id);
            Assert(sgC2.DefaultChecked && sgC2.Candidate.ReferenceKey == "K_C2", "unique mechanism+model match is default-checked");
            var sgSe1 = sug.Single(s => s.Record.Id == se1.Id);
            Assert(sgSe1.DefaultChecked && sgSe1.Candidate.ReferenceKey == "K_SE1", "unique station-wide model match is default-checked");
            var multi = sug.Where(s => s.Record.Id == c3.Id || s.Record.Id == c4.Id).ToList();
            Assert(multi.Count == 2 && multi.All(s => !s.DefaultChecked && s.Reason.Contains("多实例")), "multi-instance same-model matches default unchecked with warning reason");
        }

        static void TestZeroFrictionLocalWorkbookAndV3Robustness() {
            // 1. 扩展中文/英文表头别名匹配 + 绝不把序号/项目编号/图号误判为元件编号
            Assert(LineupTableData.MatchBomHeaderField("序号") == -1, "序号 must not map to Number");
            Assert(LineupTableData.MatchBomHeaderField("项次") == -1, "项次 must not map to Number");
            Assert(LineupTableData.MatchBomHeaderField("项目编号") == -1, "项目编号 must not map to Number");
            Assert(LineupTableData.MatchBomHeaderField("图号") == -1, "图号 must not map to Number");
            Assert(LineupTableData.MatchBomHeaderField("元件编号") == 0, "元件编号 maps to Number");
            Assert(LineupTableData.MatchBomHeaderField("位号") == 0, "位号 maps to Number");
            Assert(LineupTableData.MatchBomHeaderField("IO点位") == 1, "IO点位 maps to Address");
            Assert(LineupTableData.MatchBomHeaderField("PLC地址") == 1, "PLC地址 maps to Address");
            Assert(LineupTableData.MatchBomHeaderField("名称/描述") == 3, "名称/描述 maps to Description");
            Assert(LineupTableData.MatchBomHeaderField("元件名称") == 3, "元件名称 maps to Description");
            Assert(LineupTableData.MatchBomHeaderField("功能描述") == 3, "功能描述 maps to Description");
            Assert(LineupTableData.MatchBomHeaderField("规格型号") == 4, "规格型号 maps to Model");
            Assert(LineupTableData.MatchBomHeaderField("厂家") == 5, "厂家 maps to Brand");
            Assert(LineupTableData.MatchBomHeaderField("原位\nQriginal position") == 6, "V3.0 typo Qriginal position maps to Home");
            Assert(LineupTableData.MatchBomHeaderField("常开/常闭") == 6, "常开/常闭 maps to Home");
            Assert(LineupTableData.MatchBomHeaderField("所属机构") == 8, "所属机构 maps to Mechanism");
            Assert(LineupTableData.MatchBomHeaderField("所属模块") == 8, "所属模块 maps to Mechanism (not Description)");
            Assert(LineupTableData.MatchBomHeaderField("接线方式") == 9, "接线方式 maps to Connector");

            // 2. 占位编号（/、-、预留、无）不报重复 + 超 15 列（第 18 列）仍能解析 + 机构名首尾空白/换行清理 + 重复表头跳过
            var messyGrid = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 0, "序号" }, { 1, "元件编号" }, { 2, "名称/描述" }, { 3, "规格型号" }, { 17, "所属机构" } } },
                { 2, new Dictionary<int, string> { { 1, "ST110-Y1C01" }, { 2, "夹爪气缸  \n" }, { 3, "MHZL2-20D" }, { 17, "隔热垫夹爪 \n" } } },
                { 3, new Dictionary<int, string> { { 1, "ST110-Y1C01-H" }, { 2, "原位磁开" }, { 3, "D-M9B" }, { 17, "隔热垫夹爪" } } },
                { 4, new Dictionary<int, string> { { 1, "/" }, { 2, "预留位置1" }, { 3, "" }, { 17, "隔热垫夹爪" } } },
                { 5, new Dictionary<int, string> { { 1, "/" }, { 2, "预留位置2" }, { 3, "" }, { 17, "隔热垫夹爪" } } },
                { 6, new Dictionary<int, string> { { 1, "空位预留" }, { 2, "备用阀位" }, { 3, "" }, { 17, "隔热垫夹爪" } } },
                { 7, new Dictionary<int, string> { { 1, "元件编号" }, { 2, "名称/描述" }, { 3, "规格型号" } } }, // 重复表头行应跳过
                { 8, new Dictionary<int, string> { { 1, "ST110-Y1V01" }, { 2, "电磁阀1" }, { 3, "SY5120" }, { 17, "隔热垫夹爪" } } }
            };
            var messyImp = LineupXlsxReader.ParseBomGrid(messyGrid, new List<LineupCellMerge>(), false);
            Assert(messyImp.Records.Count == 6, "messy grid skips repeated header and keeps valid rows (" + messyImp.Records.Count + ")");
            var cyl = messyImp.Records.Single(r => r.Number == "ST110-Y1C01");
            Assert(cyl.Description == "夹爪气缸" && cyl.Mechanism == "隔热垫夹爪", "CleanBomCell strips trailing spaces/newlines and reads column > 15");
            var senH = messyImp.Records.Single(r => r.Number == "ST110-Y1C01-H");
            Assert(senH.Category == "气缸传感器" && senH.CylinderId == cyl.Id, "hyphenated -H sensor links to parent cylinder");
            var tmpProj = new LineupProject { Records = messyImp.Records };
            Assert(LineupWorkflowOps.ResolveParentCylinder(tmpProj, senH) == cyl, "ResolveParentCylinder trims trailing hyphen before matching");
            Assert(messyImp.Records.Count(r => string.IsNullOrEmpty(r.Number)) == 3, "placeholder numbers /, 空位预留 cleared to empty without duplicate error");

            // 3. 多 Sheet 兜底（Sheet0=说明，Sheet1=自定义 BOM 名）+ ReadForWorkflow 自动合并原表重复编号
            string tmpDir = Path.Combine(Path.GetTempPath(), "tg-lineup-v3-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try {
                string multiPath = Path.Combine(tmpDir, "multi-sheet-dup.xlsx");
                WriteCustomTwoSheetXlsx(multiPath);

                bool strictThrew = false;
                try { LineupXlsxReader.Read(multiPath, false); }
                catch (InvalidDataException ex) { strictThrew = ex.Message.Contains("编号重复"); }
                Assert(strictThrew, "strict Read still throws 编号重复 on duplicate SK numbers in fallback BOM sheet");

                List<string> merged;
                var wfImp = LineupXlsxReader.ReadForWorkflow(multiPath, out merged);
                Assert(merged.Count == 1 && merged[0] == "110-E01", "ReadForWorkflow merges duplicate 110-E01 and reports it");
                var mergedE01 = wfImp.Records.Single(r => r.Number == "110-E01");
                Assert(mergedE01.Description == "伺服电机" && mergedE01.Model == "HG-KR43" && mergedE01.Brand == "三菱",
                    "ReadForWorkflow preserves exact SK number and merges richer fields from duplicate row");
                Assert(wfImp.Records.Any(r => r.Number == "110-Y1C01") && wfImp.Records.Any(r => r.Number == "110-Y1V01"),
                    "multi-sheet fallback finds BOM on non-standard tab ST110电气清单 after 说明 sheet");
            } finally {
                try { Directory.Delete(tmpDir, true); } catch { }
            }

            // 4. CAD 页签匹配 + 模板占位表头识别
            Assert(LineupXlsxReader.PickCadSheetIndex(new[] { "说明", "LineUP第二版_BOM", "LineUP第三版-CAD", "LineUP第三版_CAD(2)" }) == 2,
                "PickCadSheetIndex prefers LineUP第三版-CAD over backup (2)");
            Assert(LineupXlsxReader.PickCadSheetIndex(new[] { "说明", "BOM", "CAD位置图" }) == 2,
                "PickCadSheetIndex recognizes CAD位置图");
            Assert(!LineupWorkflowOps.IsExistingCalloutNumber("Y1C*/Y1C*H/*W/SE/E\n电气元件编号"),
                "IsExistingCalloutNumber rejects company V3.0 template placeholder header");
            Assert(!LineupWorkflowOps.IsExistingCalloutNumber("元件编号"), "IsExistingCalloutNumber rejects 元件编号 header");
            Assert(!LineupWorkflowOps.IsExistingCalloutNumber("预留"), "IsExistingCalloutNumber rejects placeholder 预留");
            Assert(LineupWorkflowOps.IsExistingCalloutNumber("110-Y1C01"), "IsExistingCalloutNumber accepts real SK cylinder number");
            Assert(LineupWorkflowOps.IsExistingCalloutNumber("110-Y1V01"), "IsExistingCalloutNumber accepts real SK valve number");
            Assert(LineupWorkflowOps.IsExistingCalloutNumber("SE01"), "IsExistingCalloutNumber accepts SE01");

            // 5. 阀岛同岛阀片筛选 + 共用模型计数 + 重合坐标扇形错开
            var islandProj = new LineupProject();
            var v1 = new LineupRecord { Category = "阀片", Number = "110-Y2V01", ReferenceKey = "K_VALVE_ISLAND", Mechanism = "夹爪" };
            var v2 = new LineupRecord { Category = "阀片", Number = "110-Y2V02", Mechanism = "夹爪" };
            var v3 = new LineupRecord { Category = "阀片", Number = "110-Y2V03", Mechanism = "压装" };
            var vOther = new LineupRecord { Category = "阀片", Number = "110-Y1V01", Mechanism = "上料" };
            islandProj.Records.AddRange(new[] { v1, v2, v3, vOther });
            var sibs = LineupWorkflowOps.FindSiblingIslandValves(islandProj, v1, true);
            Assert(sibs.Count == 2 && sibs.Contains(v2) && sibs.Contains(v3) && !sibs.Contains(vOther),
                "FindSiblingIslandValves finds only unbound sibling valves on Y2");
            v2.ReferenceKey = "K_VALVE_ISLAND";
            Assert(LineupWorkflowOps.ListSharedModelPeers(islandProj, v1).Count == 1, "ListSharedModelPeers finds shared valve sibling");
            Assert(LineupWorkflowOps.IsPrimaryMarkable(v1), "IsPrimaryMarkable includes 阀片 for valve island annotation");

            var coincident = new List<LineupLocationPoint>();
            for (int i = 0; i < 6; i++) {
                coincident.Add(new LineupLocationPoint { Id = "v" + i, Number = "110-Y2V0" + (i + 1), State = "ok", X = 0.45, Y = 0.50 });
            }
            LineupWorkflowOps.FanOutCoincidentPoints(coincident);
            for (int i = 0; i < coincident.Count; i++) {
                Assert(coincident[i].X > 0.01 && coincident[i].X < 0.99 && coincident[i].Y > 0.01 && coincident[i].Y < 0.99, "fanned point stays inside image");
                for (int j = i + 1; j < coincident.Count; j++) {
                    double d = Math.Sqrt(Math.Pow(coincident[i].X - coincident[j].X, 2) + Math.Pow(coincident[i].Y - coincident[j].Y, 2));
                    Assert(d >= 0.008, "fanned shared-model points separate pairwise (d=" + d.ToString("0.0000") + ")");
                }
            }

            // 6. 二维几何交叉消除：制造 X 深度差异诱发交叉的点集，验证 2-opt 解交叉后左右两侧交叉数均为 0
            var crossPage = new LineupCadPage {
                Name = "二维无交叉测试", Width = 1200, Height = 800,
                Points = new List<LineupLocationPoint> {
                    // 左侧故意把靠里的点放在略下方、靠边的点放在略上方以诱发纯 Y 排序交叉
                    new LineupLocationPoint { Id = "l1", Number = "110-Y1C01", Description = "远点A", State = "ok", Side = "left", X = 0.42, Y = 0.25 },
                    new LineupLocationPoint { Id = "l2", Number = "110-Y1C01H", Description = "远点A原位", State = "ok", Side = "left", X = 0.42, Y = 0.24 },
                    new LineupLocationPoint { Id = "l3", Number = "SE01", Description = "近点B", State = "ok", Side = "left", X = 0.06, Y = 0.34 },
                    new LineupLocationPoint { Id = "l4", Number = "SE02", Description = "近点C", State = "ok", Side = "left", X = 0.08, Y = 0.44 },
                    new LineupLocationPoint { Id = "l5", Number = "E01", Description = "远点D", State = "ok", Side = "left", X = 0.46, Y = 0.62 },
                    // 右侧同理
                    new LineupLocationPoint { Id = "r1", Number = "SE03", Description = "右远A", State = "ok", Side = "right", X = 0.56, Y = 0.22 },
                    new LineupLocationPoint { Id = "r2", Number = "SE04", Description = "右近B", State = "ok", Side = "right", X = 0.94, Y = 0.30 },
                    new LineupLocationPoint { Id = "r3", Number = "SE05", Description = "右远C", State = "ok", Side = "right", X = 0.58, Y = 0.52 },
                    new LineupLocationPoint { Id = "r4", Number = "E02", Description = "右近D", State = "ok", Side = "right", X = 0.92, Y = 0.58 }
                }
            };
            var crossPlan = LineupCadLayout.Solve(crossPage, 1, null, null, null);
            var leftCalls = crossPlan.Callouts.Where(c => c.Side == "left").OrderBy(c => c.ExcelRow).ToList();
            var rightCalls = crossPlan.Callouts.Where(c => c.Side == "right").OrderBy(c => c.ExcelRow).ToList();
            Assert(LineupCadLayout.CountSideCrossings(crossPlan.Callouts, "left") == 0, "2D geometric uncrossing achieves 0 crossings on left side");
            Assert(LineupCadLayout.CountSideCrossings(crossPlan.Callouts, "right") == 0, "2D geometric uncrossing achieves 0 crossings on right side");
            var c01Call = leftCalls.Single(c => c.Number == "110-Y1C01");
            var c01hCall = leftCalls.Single(c => c.Number == "110-Y1C01H");
            Assert(Math.Abs(c01Call.ExcelRow - c01hCall.ExcelRow) == 1, "uncrossing keeps cylinder + H/W cluster contiguous");

            // 7. 表头权重：左侧「No.」序号列绝不劫持右侧「SK编号」+ 英文在上双语表头（Model\n型号 / Description\n描述）+「电气元件编号」
            Assert(LineupTableData.MatchBomHeaderField("Model\n型号") == 4, "English-first bilingual Model\\n型号 maps to Model");
            Assert(LineupTableData.MatchBomHeaderField("Description\n描述") == 3, "English-first bilingual Description\\n描述 maps to Description");
            Assert(LineupTableData.MatchBomHeaderField("Brand\n品牌") == 5, "English-first bilingual Brand\\n品牌 maps to Brand");
            Assert(LineupTableData.MatchBomHeaderField("电气元件编号") == 0, "电气元件编号 maps to Number");
            var noThenSkGrid = new SortedDictionary<int, Dictionary<int, string>> {
                { 1, new Dictionary<int, string> { { 0, "No." }, { 1, "SK编号" }, { 2, "Description\n描述" }, { 3, "Model\n型号" }, { 4, "Brand\n品牌" } } },
                { 2, new Dictionary<int, string> { { 0, "1" }, { 1, "ST110-Y1C01" }, { 2, "上料气缸" }, { 3, "CDQ2B32-20Z" }, { 4, "SMC" } } },
                { 3, new Dictionary<int, string> { { 0, "2" }, { 1, "SE01" }, { 2, "到位传感器" }, { 3, "E3Z-T61" }, { 4, "OMRON" } } }
            };
            var noThenSkImp = LineupXlsxReader.ParseBomGrid(noThenSkGrid, new List<LineupCellMerge>(), false);
            Assert(noThenSkImp.Records.Count == 2 && noThenSkImp.Records[0].Number == "ST110-Y1C01" && noThenSkImp.Records[0].Model == "CDQ2B32-20Z" && noThenSkImp.Records[0].Brand == "SMC",
                "explicit SK编号 beats leading No. serial column and parses English-first bilingual headers");

            // 8. 孤立气缸传感器（清单中无所属气缸）自动纳入项目感知主器件，避免在步骤②被静默隐藏
            var orphanProj = new LineupProject();
            var pairedCyl = new LineupRecord { Category = "气缸", Number = "ST10-Y1C01", Description = "气缸1" };
            var pairedSen = new LineupRecord { Category = "气缸传感器", Number = "ST10-Y1C01H", Description = "原位", CylinderId = pairedCyl.Id };
            var orphanSen = new LineupRecord { Category = "气缸传感器", Number = "ST10-Y9C99H", Description = "孤立磁开" };
            orphanProj.Records.AddRange(new[] { pairedCyl, pairedSen, orphanSen });
            Assert(!LineupWorkflowOps.IsPrimaryMarkable(orphanProj, pairedSen), "paired cylinder sensor stays deferred in primary view");
            Assert(LineupWorkflowOps.IsPrimaryMarkable(orphanProj, orphanSen), "orphan cylinder sensor without parent cylinder is promoted to primary markable");

            // 9. 密集 24 点单侧非相邻交叉压力测试：验证升级后的非相邻交换+重插解交叉算法达到 0 交叉
            var densePage = new LineupCadPage { Name = "密集单侧非相邻交叉压测", Width = 1600, Height = 1000 };
            for (int k = 0; k < 24; k++) {
                // 交替放置近边点(X=0.06)和深内部点(X=0.44)，故意制造多层非相邻线段交叉
                double x = (k % 3 == 0) ? 0.44 : ((k % 3 == 1) ? 0.25 : 0.06);
                double y = 0.08 + k * 0.035 + ((k % 3 == 0) ? 0.04 : -0.02);
                densePage.Points.Add(new LineupLocationPoint {
                    Id = "d" + k, Number = "SE" + (k + 1).ToString("D2"), Description = "密集检测" + (k + 1),
                    State = "ok", Side = "left", X = x, Y = Math.Max(0.03, Math.Min(0.96, y))
                });
            }
            var densePlan = LineupCadLayout.Solve(densePage, 1, null, null, null);
            int denseCross = LineupCadLayout.CountSideCrossings(densePlan.Callouts, "left");
            Assert(denseCross == 0, "dense 24-point single-side non-adjacent crossing stress test achieves 0 crossings (got " + denseCross + ")");

            // 10. 独立 Excel 导出时非 BOM 自定义编号直接写静态描述与 IO，绝不写返回空白的 VLOOKUP
            string nonBomXlsx = Path.Combine(Path.GetTempPath(), "tg-nonbom-cad-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try {
                var nbProj = new LineupProject { ProjectCode = "SK26", StationCode = "ST10", LineCode = "L1" };
                nbProj.Records.Add(new LineupRecord { Category = "气缸", Number = "ST10-Y1C01", Description = "表内气缸", Model = "CDQ2B32", Brand = "SMC" });
                nbProj.CadPages.Add(new LineupCadPage {
                    Name = "混合页", Width = 800, Height = 500,
                    Points = new List<LineupLocationPoint> {
                        new LineupLocationPoint { Id = nbProj.Records[0].Id, Number = "ST10-Y1C01", Description = "表内气缸", State = "ok", X = 0.3, Y = 0.4 },
                        new LineupLocationPoint { Id = "ghost", Number = "CUSTOM-99", Description = "自定义外加件", State = "ok", X = 0.7, Y = 0.6 }
                    }
                });
                LineupXlsxWriter.Write(nonBomXlsx, nbProj, new LineupXlsxOptions { IncludeCadPages = true });
                using (var z = ZipFile.OpenRead(nonBomXlsx)) {
                    string cadXml = ReadZipText(z, "xl/worksheets/sheet4.xml");
                    string sstXml = ReadZipText(z, "xl/sharedStrings.xml");
                    Assert(sstXml.Contains("CUSTOM-99") && sstXml.Contains("自定义外加件"), "standalone xlsx writes literal strings for non-BOM CAD point");
                    Assert(CountOccurrences(cadXml, "VLOOKUP(") == 2, "standalone xlsx only writes VLOOKUP for BOM-linked point (2 formulas, not 4)");
                }
            } finally {
                try { File.Delete(nonBomXlsx); } catch { }
            }

            // 11. 若本机存在公司真实 V3.0 模版，执行只读导入验证（防真实表回归）
            string v3Template = @"d:\Antigravity工作文件夹\天工CAD插件\lineup模板\SKXX-ST110-隔热垫上线-lineup 公司内部模版-V3.0-20260610.xlsm";
            if (File.Exists(v3Template)) {
                List<string> v3Dups;
                var v3Imp = LineupXlsxReader.ReadForWorkflow(v3Template, out v3Dups);
                Assert(v3Imp.Records.Count >= 250, "real company V3.0 template imports >= 250 records (" + v3Imp.Records.Count + ")");
                Assert(v3Imp.Records.Any(r => r.Category == "气缸") && v3Imp.Records.Any(r => r.Category == "阀片")
                    && v3Imp.Records.Any(r => r.Category == "气缸传感器") && v3Imp.Records.Any(r => r.Category == "普通传感器")
                    && v3Imp.Records.Any(r => r.Category == "其他电气件"),
                    "real company V3.0 template populates all 5 BOM categories");
                Assert(!v3Imp.Records.Any(r => (r.Mechanism ?? "").EndsWith(" ") || (r.Mechanism ?? "").Contains("\n")),
                    "real company V3.0 template mechanism names have no trailing whitespace or newlines");
            }
        }

        static void WriteCustomTwoSheetXlsx(string path) {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create)) {
                WriteZipEntry(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                    + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                    + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                    + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                    + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                    + "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                    + "</Types>");
                WriteZipEntry(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                    + "</Relationships>");
                WriteZipEntry(zip, "xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
                    + "<sheets>"
                    + "<sheet name=\"说明\" sheetId=\"1\" r:id=\"rId1\"/>"
                    + "<sheet name=\"ST110电气清单\" sheetId=\"2\" r:id=\"rId2\"/>"
                    + "</sheets></workbook>");
                WriteZipEntry(zip, "xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                    + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                    + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>"
                    + "</Relationships>");
                WriteZipEntry(zip, "xl/worksheets/sheet1.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                    + "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>填表说明：此页为封面说明</t></is></c></row>"
                    + "</sheetData></worksheet>");
                WriteZipEntry(zip, "xl/worksheets/sheet2.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                    + "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
                    + "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>元件编号</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>名称/描述</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>规格型号</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>厂家</t></is></c></row>"
                    + "<row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>110-Y1C01</t></is></c><c r=\"B2\" t=\"inlineStr\"><is><t>夹爪气缸</t></is></c><c r=\"C2\" t=\"inlineStr\"><is><t>CDQ2B32-20Z</t></is></c><c r=\"D2\" t=\"inlineStr\"><is><t>SMC</t></is></c></row>"
                    + "<row r=\"3\"><c r=\"A3\" t=\"inlineStr\"><is><t>110-Y1V01</t></is></c><c r=\"B3\" t=\"inlineStr\"><is><t>电磁阀</t></is></c><c r=\"C3\" t=\"inlineStr\"><is><t>SY5120</t></is></c><c r=\"D3\" t=\"inlineStr\"><is><t>SMC</t></is></c></row>"
                    + "<row r=\"4\"><c r=\"A4\" t=\"inlineStr\"><is><t>110-E01</t></is></c><c r=\"B4\" t=\"inlineStr\"><is><t>伺服电机</t></is></c><c r=\"C4\" t=\"inlineStr\"><is><t></t></is></c><c r=\"D4\" t=\"inlineStr\"><is><t></t></is></c></row>"
                    + "<row r=\"5\"><c r=\"A5\" t=\"inlineStr\"><is><t>110-E01</t></is></c><c r=\"B5\" t=\"inlineStr\"><is><t>伺服驱动器</t></is></c><c r=\"C5\" t=\"inlineStr\"><is><t>HG-KR43</t></is></c><c r=\"D5\" t=\"inlineStr\"><is><t>三菱</t></is></c></row>"
                    + "</sheetData></worksheet>");
            }
        }

        static void WriteZipEntry(ZipArchive zip, string entryName, string content) {
            var entry = zip.CreateEntry(entryName);
            using (var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false))) sw.Write(content);
        }

        static string ReadZipText(ZipArchive zip, string entryName) {
            using (var sr = new StreamReader(zip.GetEntry(entryName).Open(), Encoding.UTF8)) return sr.ReadToEnd();
        }

        static int CountOccurrences(string text, string sub) {
            int n = 0, pos = 0;
            while ((pos = text.IndexOf(sub, pos, StringComparison.Ordinal)) >= 0) { n++; pos += sub.Length; }
            return n;
        }
    }
}
