using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TianGongCadSuite {
    // 快速出清单的核心纯逻辑：八大类自动分类、加工件筛选、表头推断、标准命名、导出前校验。
    // 不依赖 CAD / WinForms，全部在 tests/pure 里覆盖。
    public static class BomRules {
        // 对应《编码申请-加工件.xlsx》的「八大类」sheet（严格一致，确保 VLOOKUP 命中）
        public static readonly string[] CategoryErpNames = {
            "",
            "大焊接件",
            "焊接小件",
            "机加大板",
            "机加小件",
            "车床件",
            "钣金件",
            "非金属件",
            "铝型材"
        };

        public static readonly string[] CategoryLabels = {
            "1-大焊接件",
            "2-焊接小件",
            "3-机加大板",
            "4-机加小件",
            "5-车床件",
            "6-钣金件",
            "7-非金属件",
            "8-铝型材"
        };

        // 对应天工内置属性卡（IntelligentTool\Property.xml）的「零件八大类」下拉选项文本
        public static readonly string[] HostPropCardCategoryNames = {
            "",
            "1类大焊接件",
            "2类小焊接件",
            "3类大板",
            "4类小机加件",
            "5类车床件",
            "6类钣金",
            "7类非金属件",
            "8类型材"
        };

        public static string ErpCategoryName(int category) {
            if (category >= 1 && category <= 8) return CategoryErpNames[category];
            return CategoryErpNames[4];
        }

        public static string CategoryLabel(int category) {
            if (category >= 1 && category <= 8) return CategoryLabels[category - 1];
            return CategoryLabels[3];
        }

        public static string HostPropCardCategoryName(int category) {
            if (category >= 1 && category <= 8) return HostPropCardCategoryNames[category];
            return HostPropCardCategoryNames[4];
        }

        public static int ParseCategory(string text) {
            string s = (text ?? "").Trim();
            if (s.Length == 0) return 0;
            int n;
            if (int.TryParse(s, out n) && n >= 1 && n <= 8) return n;
            if (s[0] >= '1' && s[0] <= '8') return s[0] - '0';
            for (int i = 1; i <= 8; i++) {
                if (s.IndexOf(CategoryErpNames[i], StringComparison.OrdinalIgnoreCase) >= 0) return i;
            }
            if (s.IndexOf("大焊", StringComparison.Ordinal) >= 0) return 1;
            if (s.IndexOf("小焊", StringComparison.Ordinal) >= 0 || s.IndexOf("焊接", StringComparison.Ordinal) >= 0) return 2;
            if (s.IndexOf("大板", StringComparison.Ordinal) >= 0) return 3;
            if (s.IndexOf("机加", StringComparison.Ordinal) >= 0) return 4;
            if (s.IndexOf("车床", StringComparison.Ordinal) >= 0) return 5;
            if (s.IndexOf("钣金", StringComparison.Ordinal) >= 0) return 6;
            if (s.IndexOf("非金属", StringComparison.Ordinal) >= 0) return 7;
            if (s.IndexOf("型材", StringComparison.Ordinal) >= 0 || s.IndexOf("PC", StringComparison.OrdinalIgnoreCase) >= 0) return 8;
            return 0;
        }

        // ---- 八大类自动判别（严格遵循公司清单《八大类区分规则》） ----
        // 1类大焊接件：长度 > 1200mm 或 重量 > 100kg
        // 2类小焊接件：除 1 类以外的所有焊接件
        // 3类大板：长度 > 800mm 的大机加件（厚度 6mm 以上并且有表面处理要求的属于机加件）
        // 4类小机加件：800mm 以下的所有机加件
        // 5类车床件：车床加工零件类
        // 6类钣金：钣金件零件类
        // 7类非金属件：非金属零件类
        // 8类型材：型材类、PC板类
        // 注意：.NET 正则默认 Unicode 模式下 \b 把中文当作 \w，导致 \bPC\b 匹配不到「透明PC」「茶色PC」「阻燃pc」；
        // 因此英文牌号边界一律使用 ASCII 字母数字负向前后瞻 (?<![A-Za-z0-9]) / (?![A-Za-z0-9])。
        static readonly Regex WeldExplicitName = new Regex(@"(?:焊接|焊件|焊合|焊架|拼焊|焊框|焊座|焊成)", RegexOptions.IgnoreCase);
        static readonly Regex HeatSinkPlateHint = new Regex(@"导热板", RegexOptions.IgnoreCase);
        static readonly Regex SteelMaterial = new Regex(
            @"(?:Q235|Q345|45#|#45|(?<![A-Za-z0-9])(?:C45|S235|S45C|40Cr|42CrMo|35CrMo|42CrMoV|Cr12[A-Za-z0-9]*|SKD11|P20|65Mn|4Cr13|4140|50BV30|60Si2Mn|16MNCR5|31CrMoV9|NM500|S2|T12|A3)(?![A-Za-z0-9])|1\.4404|SUS\d|(?<![A-Za-z0-9])(?:304|316L?|201|440C)(?![A-Za-z0-9])|不锈钢|碳钢|合金钢|模具钢|钨钢|方管|SPCC|SGCC|SECC|ST12|DC01|冷轧板|镀锌)",
            RegexOptions.IgnoreCase);
        static readonly Regex SteelStructName = new Regex(@"(?:方管|方通|矩管|矩形管|钢管|圆管|槽钢|角钢|工字钢|扁钢|H型钢|角撑板|加强筋)", RegexOptions.IgnoreCase);
        static readonly Regex ProfileMaterial = new Regex(
            @"(?:6063|铝型材|Aluminum\s*Profile|角铝|欧标型材|工业型材|流水线型材|槽铝|(?<![A-Za-z0-9])PC(?![A-Za-z0-9])|PC板|聚碳酸酯|耐力板|防静电PC)",
            RegexOptions.IgnoreCase);
        static readonly Regex ProfileAccessoryName = new Regex(
            @"(?:型材|角铝)(?:安装板|固定板|连接板|转接板|底板|盖板|垫板|压板|固定块|压块|垫块|连接块|转接块|滑块|螺母|堵头|端盖|角件|角码|合页|铰链|脚座|脚杯|支座)",
            RegexOptions.IgnoreCase);
        static readonly Regex ProfileStrongName = new Regex(
            @"(?:铝型材|欧标型材|工业型材|流水线型材|槽铝|角铝|PC板|聚碳酸酯|耐力板|防静电PC|透明PC|茶色PC|阻燃PC|封板PC|PC封板|PC护板|PC门|PC窗|PC罩|PC视窗|有机玻璃PC)",
            RegexOptions.IgnoreCase);
        static readonly Regex ProfileCatalogCode = new Regex(@"(?<![A-Za-z0-9])(?:HFS\d|NFSL|G408|103030)", RegexOptions.IgnoreCase);
        static readonly Regex ProfileGenericName = new Regex(@"型材", RegexOptions.IgnoreCase);
        static readonly Regex ProfileSectionSpec = new Regex(
            @"(?:(?<![A-Za-z0-9])(?:1515|2020|2040|2060|2080|3030|3060|3090|4040|4080|40120|40160|4545|4590|5050|50100|6060|8080|80160|9090|100100)(?![0-9])|(?<![0-9])(?:20|30|40|45|50|60|80|90|100)\s*[xX×*]\s*(?:20|30|40|45|50|60|80|90|100|120|160)(?![0-9]))",
            RegexOptions.IgnoreCase);
        static readonly Regex NonMetalMaterial = new Regex(
            @"(?:POM|赛钢|聚甲醛|尼龙|NYLON|PA6G?|PA66|PA12|MC尼龙|MC901|电木|胶木|红胶木|酚醛|FR-?4|玻纤|玻璃纤维|环氧|PEEK|PPSU|(?<![A-Za-z0-9])PSU(?![A-Za-z0-9])|PTFE|四氟|特氟龙|优力胶|优力橡胶|聚氨酯|PUA\d*|(?<![A-Za-z0-9])(?:PU|PUR)(?![A-Za-z0-9])|橡胶|硅胶|氟胶|PVC|(?<![A-Za-z0-9])(?:PP|PE|PET|PI|PLA|TPU|TPE|ABS)(?![A-Za-z0-9])|PE\d{3,4}|HDPE|UHMW|PE-HMW|聚乙烯|聚丙烯|聚氯乙烯|亚克力|PMMA|有机玻璃|防静电板|合成石|绝缘板|陶瓷|高透玻璃|钢化玻璃|玻璃|碳纤维)",
            RegexOptions.IgnoreCase);
        static readonly Regex NonMetalName = new Regex(
            @"(?:亚克力|电木|尼龙|优力胶|聚氨酯|橡胶垫|硅胶垫|特氟龙|四氟|绝缘垫|绝缘块|防静电垫|玻纤板|合成石|有机玻璃|赛钢|(?<![A-Za-z0-9])POM(?![A-Za-z0-9]))",
            RegexOptions.IgnoreCase);
        static readonly Regex LatheMaterial = new Regex(@"(?:光轴|硬光轴|空心光轴|Light\s*shaft|螺杆)", RegexOptions.IgnoreCase);
        static readonly Regex BlockOrPlateSuffix = new Regex(@"(?:座|块|板|架|支架|支座|底座|压板|夹块|箱|壳|罩|盒|槽)$", RegexOptions.IgnoreCase);
        static readonly Regex LatheStrongName = new Regex(
            @"(?:光轴|转轴|主轴|芯轴|心轴|销轴|台阶轴|传动轴|花键轴|滚轴|辊轴|定位销|圆柱销|衬套|轴套|隔套|垫套|铜套|钢套|导套|定位套|导向套|转接套|滚轮|压轮|导轮|靠轮|滚筒|辊筒|导向柱|导柱|螺柱|螺杆|丝杆|丝杠|顶杆|推杆|拉杆|柱塞|顶针|法兰盘|法兰轴|衬圈|隔圈|圆螺母|锁紧螺母|调节螺母|堵头|喷嘴|吸嘴)",
            RegexOptions.IgnoreCase);
        static readonly Regex LatheWeakName = new Regex(@"(?:轴|销|套|辊|柱|杆|轮|法兰)$", RegexOptions.IgnoreCase);
        static readonly Regex SheetStrongName = new Regex(
            @"(?:钣金|折弯|护罩|罩壳|防尘罩|防护罩|折边|翻边|包边|电控箱|接线盒|机箱|线槽|走线槽|接油盘|接料盘|接水盘|水盘|料斗|漏斗)",
            RegexOptions.IgnoreCase);
        static readonly Regex SheetWeakName = new Regex(@"(?:护板|封板|侧板|挡板|门板|盖板|托盘|挡水板)", RegexOptions.IgnoreCase);
        static readonly Regex SheetMaterial = new Regex(@"(?:SPCC|SGCC|SECC|ST12|DC01|冷轧板|镀锌板|镀锌花纹板|不锈钢花纹板|铝花纹板|花纹板|薄板)", RegexOptions.IgnoreCase);
        static readonly Regex FastenerOrHardwareChild = new Regex(
            @"(?:螺钉|螺栓|螺母|垫圈|平垫|弹垫|销钉|圆柱销|轴承|弹簧|卡簧|挡圈|铆钉|角件|角码|端盖|堵头|脚杯|脚轮|万向轮|合页|铰链|把手|拉手|滑块|T型螺母|船型螺母|弹性螺母|连接件|锁扣|插销|磁吸|门碰|气缸|电机|传感器|接头|导轨|丝杆|联轴器|MISUMI|GB╱T|GB/T|GB\s*\d|ISO|DIN|JIS|ANSI|SMC|FESTO|AIRTAC|THK|HIWIN|NSK|SKF|OMRON|KEYENCE|SICK|IGUS|Screw|Bolt|Nut|Washer|Bearing)",
            RegexOptions.IgnoreCase);
        static readonly Regex CompanyDrawingPrefixStrip = new Regex(@"^[A-Za-z]{2,6}\d{2}\.\d{2}[A-Za-z0-9]*-[A-Za-z0-9-]+", RegexOptions.IgnoreCase);

        static string StripDrawingPrefix(string fileBase) {
            if (string.IsNullOrEmpty(fileBase)) return "";
            return CompanyDrawingPrefixStrip.Replace(fileBase, "").Trim();
        }

        static bool IsSteelMaterial(string mat) {
            return !string.IsNullOrEmpty(mat) && SteelMaterial.IsMatch(mat);
        }

        // 判定装配子件是否属于铝型材（供装配体子件投票区分「铝型材框架组件」与「钢制焊接框架」）
        public static bool IsExtrusionProfileChild(string filePath, string partName, string material, bool geometryIsProfile) {
            string mat = (material ?? "").Trim();
            string name = (partName ?? "").Trim();
            string fileBase = "";
            try { fileBase = Path.GetFileNameWithoutExtension(filePath ?? "") ?? ""; } catch { }
            string specText = name + " " + StripDrawingPrefix(fileBase);
            if (HeatSinkPlateHint.IsMatch(mat) || HeatSinkPlateHint.IsMatch(name)) return false;
            if (ProfileAccessoryName.IsMatch(name)) return false;
            if (IsSteelMaterial(mat) || SteelStructName.IsMatch(specText)) return false;
            if (ProfileMaterial.IsMatch(mat)) return true;
            if (ProfileStrongName.IsMatch(name) || ProfileStrongName.IsMatch(fileBase)) return true;
            if (ProfileCatalogCode.IsMatch(specText)) return true;
            if (ProfileGenericName.IsMatch(name) || ProfileGenericName.IsMatch(fileBase)) return true;
            if (ProfileSectionSpec.IsMatch(specText) && !NonMetalMaterial.IsMatch(mat) && !SheetMaterial.IsMatch(mat)) return true;
            if (geometryIsProfile && !NonMetalMaterial.IsMatch(mat)) return true;
            return false;
        }

        // 判定装配子件是否属于钢制结构件/方管焊接子件
        public static bool IsSteelWeldChild(string filePath, string partName, string material) {
            string mat = (material ?? "").Trim();
            string name = (partName ?? "").Trim();
            string fileBase = "";
            try { fileBase = Path.GetFileNameWithoutExtension(filePath ?? "") ?? ""; } catch { }
            string all = name + " " + fileBase;
            if (WeldExplicitName.IsMatch(all) || SteelStructName.IsMatch(all)) return true;
            if (IsSteelMaterial(mat)) return true;
            return false;
        }

        public static bool IsFastenerOrHardwareName(string filePath, string partName) {
            string dir = "";
            string fileBase = "";
            try {
                dir = Path.GetDirectoryName(filePath ?? "") ?? "";
                fileBase = Path.GetFileNameWithoutExtension(filePath ?? "") ?? "";
            } catch { }
            if (dir.IndexOf("Standard Parts", StringComparison.OrdinalIgnoreCase) >= 0 || dir.IndexOf("标准件", StringComparison.Ordinal) >= 0) return true;
            string all = (partName ?? "") + " " + fileBase;
            return FastenerOrHardwareChild.IsMatch(all) || VendorPrefix.IsMatch(fileBase) || BearingCode.IsMatch(fileBase);
        }

        // 汇总装配体所有下属结构子件的型材/钢焊倾向（纯逻辑，tests/pure 可直接测）
        public static void SummarizeAssemblyChildren(
            string asmPath,
            IDictionary<string, List<string>> childrenOf,
            IDictionary<string, BomItem> itemByPath,
            out int structuralCount,
            out int profileCount,
            out int steelWeldCount) {
            structuralCount = 0;
            profileCount = 0;
            steelWeldCount = 0;
            if (string.IsNullOrEmpty(asmPath) || childrenOf == null) return;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AccumulateAssemblyChildSignals(asmPath, childrenOf, itemByPath, visited, ref structuralCount, ref profileCount, ref steelWeldCount);
        }

        static void AccumulateAssemblyChildSignals(
            string asmPath,
            IDictionary<string, List<string>> childrenOf,
            IDictionary<string, BomItem> itemByPath,
            HashSet<string> visited,
            ref int structuralCount,
            ref int profileCount,
            ref int steelWeldCount) {
            if (!visited.Add(asmPath)) return;
            List<string> kids;
            if (!childrenOf.TryGetValue(asmPath, out kids) || kids == null) return;
            for (int i = 0; i < kids.Count; i++) {
                string k = kids[i];
                if (string.IsNullOrEmpty(k)) continue;
                if (k.EndsWith(".asm", StringComparison.OrdinalIgnoreCase) && childrenOf.ContainsKey(k)) {
                    AccumulateAssemblyChildSignals(k, childrenOf, itemByPath, visited, ref structuralCount, ref profileCount, ref steelWeldCount);
                    continue;
                }
                BomItem child = null;
                if (itemByPath != null) itemByPath.TryGetValue(k, out child);
                string pn = child != null ? child.PartName : "";
                string mt = child != null ? child.Material : "";
                bool geomProf = child != null && child.GeometryIsProfile;
                if (IsFastenerOrHardwareName(k, pn)) continue;
                structuralCount++;
                if (IsExtrusionProfileChild(k, pn, mt, geomProf)) profileCount++;
                else if (IsSteelWeldChild(k, pn, mt)) steelWeldCount++;
            }
        }

        public static int ClassifyCategory(BomItem item, out string reason) {
            reason = "";
            if (item == null) return 4;
            string mat = (item.Material ?? "").Trim();
            string name = (item.PartName ?? "").Trim();
            string fileBase = "";
            try { fileBase = Path.GetFileNameWithoutExtension(item.ModelPath ?? "") ?? ""; } catch { }
            string strippedFileBase = StripDrawingPrefix(fileBase);
            string combinedName = strippedFileBase.Length > 0 ? (name + " " + strippedFileBase) : name;
            string fullNameText = fileBase.Length > 0 && !string.Equals(fileBase, name, StringComparison.OrdinalIgnoreCase)
                ? (name + " " + fileBase) : name;
            bool hasMetrics = item.MetricsLoaded && (item.MaxLengthMm > 0 || item.MassKg > 0);
            string metricTag = BuildMetricTag(item);
            bool steelMat = IsSteelMaterial(mat);
            bool steelStruct = SteelStructName.IsMatch(fullNameText);
            bool heatSinkPlate = HeatSinkPlateHint.IsMatch(mat) || HeatSinkPlateHint.IsMatch(name);
            bool profileAccessory = ProfileAccessoryName.IsMatch(name);

            // 1. 名称明确标为焊接件（如「焊接框架」「方管焊件」「拼焊底座」）-> 1类大焊接件 / 2类焊接小件
            if (WeldExplicitName.IsMatch(fullNameText)) {
                if (hasMetrics && (item.MaxLengthMm > 1200.0 || item.MassKg > 100.0)) {
                    reason = "大焊接件" + metricTag;
                    return 1;
                }
                reason = "小焊接件（按名称）" + metricTag;
                return 2;
            }

            // 2. 型材类 / PC板类 -> 8（必须在 .asm 焊接件兜底之前判定，防止铝型材框架/型材支架装配体被误判为焊接件！）
            if (!heatSinkPlate && ProfileMaterial.IsMatch(mat)) {
                reason = "型材/PC板（按材料 " + mat + "）" + metricTag;
                return 8;
            }
            if (!heatSinkPlate && !profileAccessory) {
                if (ProfileStrongName.IsMatch(name) || ProfileStrongName.IsMatch(fileBase)) {
                    reason = "型材/PC板（按名称）" + metricTag;
                    return 8;
                }
                if (!steelMat && !steelStruct && ProfileCatalogCode.IsMatch(combinedName)) {
                    reason = "铝型材（按型材型号）" + metricTag;
                    return 8;
                }
                if (!steelMat && !steelStruct && (ProfileGenericName.IsMatch(name) || ProfileGenericName.IsMatch(fileBase))) {
                    reason = (item.IsAssembly ? "型材组件（按名称）" : "型材（按名称）") + metricTag;
                    return 8;
                }
                if (!steelMat && !steelStruct && !item.IsSheetMetal && !NonMetalMaterial.IsMatch(mat) && !SheetMaterial.IsMatch(mat)
                    && ProfileSectionSpec.IsMatch(combinedName)) {
                    reason = "铝型材（按型材截面规格）" + metricTag;
                    return 8;
                }
            }
            if (!steelMat && !steelStruct && !item.IsSheetMetal && !NonMetalMaterial.IsMatch(mat) && item.GeometryIsProfile) {
                reason = "铝型材（三维 T 型槽特征）" + metricTag;
                return 8;
            }
            if (item.IsAssembly && !steelMat && !steelStruct
                && item.AssemblyProfileChildCount > 0
                && item.AssemblyProfileChildCount >= item.AssemblyWeldSteelChildCount) {
                reason = "型材组件（含 " + item.AssemblyProfileChildCount + " 个型材子件）" + metricTag;
                return 8;
            }

            // 3. 非型材的 .asm 装配体 -> 1类大焊接件 / 2类小焊接件（若整件为非金属组件则归 7 类）
            if (item.IsAssembly) {
                if (NonMetalMaterial.IsMatch(mat) && item.AssemblyWeldSteelChildCount == 0) {
                    reason = "非金属组件（材料 " + mat + "）" + metricTag;
                    return 7;
                }
                if (hasMetrics && (item.MaxLengthMm > 1200.0 || item.MassKg > 100.0)) {
                    reason = "大焊接件" + metricTag;
                    return 1;
                }
                reason = "小焊接件" + (metricTag.Length > 0 ? metricTag : "（装配体）");
                return 2;
            }

            // 4. 非金属件 -> 7
            if (NonMetalMaterial.IsMatch(mat)) {
                reason = "非金属（材料 " + mat + "）" + metricTag;
                return 7;
            }
            if (mat.Length == 0 && NonMetalName.IsMatch(name)) {
                reason = "非金属（按名称）" + metricTag;
                return 7;
            }

            // 5. 钣金件 -> 6（.psm 文件明确是钣金）
            if (item.IsSheetMetal) {
                reason = "钣金件（.psm）" + metricTag;
                return 6;
            }

            // 6. 车床件 -> 5（光轴类材料、三维回转体特征、明确车床件名称、或弱名称 + 回转外形）
            bool blockOrPlate = BlockOrPlateSuffix.IsMatch(name);
            if (!blockOrPlate && LatheMaterial.IsMatch(mat)) {
                reason = "车床件（材料 " + mat + "）" + metricTag;
                return 5;
            }
            if (item.GeometryIsLathe && !SheetStrongName.IsMatch(name) && !SheetMaterial.IsMatch(mat)) {
                reason = "车床件（三维回转体特征）" + metricTag;
                return 5;
            }
            if (!blockOrPlate && LatheStrongName.IsMatch(name)) {
                reason = "车床件（按名称）" + metricTag;
                return 5;
            }
            if (!blockOrPlate && LatheWeakName.IsMatch(name) && hasMetrics && IsCylindricalBox(item)) {
                reason = "车床件（回转外形）" + metricTag;
                return 5;
            }

            // 7. 钣金件（非 .psm 的薄板/折弯件） -> 6
            bool hasSurface = !string.IsNullOrWhiteSpace(item.SurfaceTreatment)
                && !string.Equals(item.SurfaceTreatment.Trim(), "无", StringComparison.Ordinal)
                && !string.Equals(item.SurfaceTreatment.Trim(), "/", StringComparison.Ordinal)
                && !string.Equals(item.SurfaceTreatment.Trim(), "-", StringComparison.Ordinal);
            if (SheetStrongName.IsMatch(name)) {
                reason = "钣金件（按名称）" + metricTag;
                return 6;
            }
            if (SheetMaterial.IsMatch(mat)) {
                reason = "钣金件（材料 " + mat + "）" + metricTag;
                return 6;
            }
            if (SheetWeakName.IsMatch(name) && (!hasMetrics || item.MinThickMm <= 6.0 || item.MinThickMm == 0)) {
                reason = "钣金件（薄板名称）" + metricTag;
                return 6;
            }
            if (hasMetrics && item.MinThickMm > 0 && item.MinThickMm < 6.0 && !hasSurface) {
                reason = "钣金件（薄板 " + item.MinThickMm.ToString("0.#", CultureInfo.InvariantCulture) + "mm）";
                return 6;
            }

            // 8. 机加件：长度 > 800mm -> 3类大板；否则 -> 4类小机加件
            if (hasMetrics && item.MaxLengthMm > 800.0) {
                reason = "机加大板" + metricTag;
                return 3;
            }
            reason = "机加小件" + metricTag;
            return 4;
        }

        static bool IsCylindricalBox(BomItem item) {
            if (item.MinThickMm <= 0 || item.MidDimMm <= 0 || item.MaxLengthMm <= 0) return false;
            // 回转体至少有两个包围盒方向尺寸近似相等（误差 <= 5%）
            double d1 = Math.Abs(item.MidDimMm - item.MinThickMm) / Math.Max(1.0, item.MidDimMm);
            double d2 = Math.Abs(item.MaxLengthMm - item.MidDimMm) / Math.Max(1.0, item.MaxLengthMm);
            return d1 <= 0.05 || d2 <= 0.05;
        }

        static string BuildMetricTag(BomItem item) {
            if (!item.MetricsLoaded) return "";
            var parts = new List<string>();
            if (item.MaxLengthMm > 0) parts.Add(Math.Round(item.MaxLengthMm).ToString("0", CultureInfo.InvariantCulture) + "mm");
            if (item.MassKg > 0) parts.Add(item.MassKg.ToString("0.0", CultureInfo.InvariantCulture) + "kg");
            return parts.Count > 0 ? "（" + string.Join(" / ", parts.ToArray()) + "）" : "";
        }

        // ---- 加工件筛选与工程图配对 ----
        static readonly Regex VendorPrefix = new Regex(@"^(MISUMI|OMRON|SMC|CKD|FESTO|AIRTAC|THK|HIWIN|NSK|SKF|KEYENCE|SICK|IGUS|MV-|MVL-|PISCO|KOGANEI|NBK|GB|GB╱T|GB/T|ISO|DIN|JIS|ANSI|IDEC|HW1|BM-)", RegexOptions.IgnoreCase);
        static readonly Regex StdPartWords = new Regex(@"螺钉|螺栓|螺母|垫圈|垫片|弹垫|平垫|销钉|圆柱销|轴承|弹簧|卡簧|挡圈|铆钉|拉铆|铰链|把手|脚杯|万向轮|气缸|电机|传感器|接头|堵头|导轨|滑块|丝杆|联轴器|蜂鸣器|指示灯|钥匙开关|平头按钮|Bearing|Screw|Bolt|Nut|Washer", RegexOptions.IgnoreCase);
        static readonly Regex BearingCode = new Regex(@"^B?\d{3,5}(ZZ|2RS|RS)?$", RegexOptions.IgnoreCase);
        static readonly Regex CompanyDrawingPattern = new Regex(@"^[A-Za-z]{2,6}\d{2}\.\d{2}[A-Za-z0-9]*-[A-Za-z0-9]+", RegexOptions.IgnoreCase);
        static readonly Regex PureCompanyDrawingPattern = new Regex(@"^[A-Za-z]{2,6}\d{2}\.\d{2}[A-Za-z0-9]*(?:-[A-Za-z0-9]+)+$", RegexOptions.IgnoreCase);
        static readonly Regex CompanyDrawingCodePrefixPattern = new Regex(@"^([A-Za-z]{2,6}\d{2}\.\d{2}[A-Za-z0-9]*(?:-[A-Za-z0-9]+)+)", RegexOptions.IgnoreCase);
        static readonly Regex ProjectPrefixPattern = new Regex(@"^([A-Za-z]{1,6}\d{2}\.\d{2}[A-Za-z0-9]*)", RegexOptions.IgnoreCase);

        public static string ExtractProjectCode(string name) {
            var m = ProjectPrefixPattern.Match((name ?? "").Trim());
            return m.Success ? m.Groups[1].Value : "";
        }

        public static bool HasCompanyDrawingNumber(string name) {
            return CompanyDrawingPattern.IsMatch((name ?? "").Trim());
        }

        // 整个文件名主体本身就是纯粹的公司标准图号（如 SK26.01-L0-OP10-01-100 / YF25.07G01-L1-M30-02-07），
        // 不含后缀中文说明（如 SK26.01-SD-15-009 气缸支架）或其它附加后缀。
        public static bool IsPureCompanyDrawingNumber(string name) {
            return PureCompanyDrawingPattern.IsMatch((name ?? "").Trim());
        }

        // 提取文件名主体开头的公司标准图号前缀（纯图号返回其本身；「SK26.01-SD-15-009 气缸支架」/「SK26.01-SD-15-009-气缸支架」返回「SK26.01-SD-15-009」；非公司编码返回空串）。
        public static string ExtractCompanyDrawingNumber(string name) {
            var m = CompanyDrawingCodePrefixPattern.Match((name ?? "").Trim());
            return m.Success ? m.Groups[1].Value : "";
        }

        public static bool IsCustomBomPart(string filePath, string topProject, bool hasDraft, out string reason) {
            reason = "";
            string name = Path.GetFileNameWithoutExtension(filePath ?? "");
            string dir = Path.GetDirectoryName(filePath ?? "") ?? "";
            if (dir.IndexOf("Standard Parts", StringComparison.OrdinalIgnoreCase) >= 0 || dir.IndexOf("标准件", StringComparison.Ordinal) >= 0) {
                reason = "标准件库";
                return false;
            }
            if (VendorPrefix.IsMatch(name) || BearingCode.IsMatch(name)) {
                reason = "外购件 / 标准件";
                return false;
            }
            // 有同名工程图的一律默认是待出清单的加工件（放在外购词正则之前，避免「气缸支架 / 电机安装板 / 轴承座 / 传感器支架 / 调整垫片」等自制件误判为外购件）
            if (hasDraft) return true;
            // 有公司图号（如 SK26.01-SD-15-009 气缸支架）默认视为加工件
            string p = ExtractProjectCode(name);
            if (HasCompanyDrawingNumber(name)) {
                if (!string.IsNullOrEmpty(topProject) && !string.Equals(p, topProject, StringComparison.OrdinalIgnoreCase)) {
                    reason = "别的项目（" + p + "）";
                    return false;
                }
                return true;
            }
            if (StdPartWords.IsMatch(name)) {
                reason = "外购件 / 标准件";
                return false;
            }
            if (!string.IsNullOrEmpty(topProject) && p.Length == 0) {
                reason = "非公司图号";
                return false;
            }
            reason = "未配对工程图且非标准图号";
            return false;
        }

        // 从装配直接子项映射（父装配路径 -> 直接可见子实例路径列表，含同层重复实例）按 DAG 递归累乘全树真实总数量。
        // 例：总装含 4 个子装配 A，每个 A 含 2 个零件 P → P 的总数量 = 4 × 2 = 8。
        // 同层先汇总局部计数再递归，并用路径 visiting 集防异常循环引用，既保持每个子装配只做一次 COM 遍历又保证数量准确。
        internal static Dictionary<string, int> ComputeAssemblyCounts(string rootPath, IDictionary<string, List<string>> childrenOf) {
            var total = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(rootPath) || childrenOf == null) return total;
            AccumulateAssemblyCounts(rootPath, 1, childrenOf, total, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return total;
        }

        static void AccumulateAssemblyCounts(string asmPath, int multiplier, IDictionary<string, List<string>> childrenOf,
            Dictionary<string, int> total, HashSet<string> visiting) {
            if (multiplier <= 0 || !visiting.Add(asmPath)) return;
            try {
                List<string> kids;
                if (!childrenOf.TryGetValue(asmPath, out kids) || kids == null || kids.Count == 0) return;
                var local = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < kids.Count; i++) {
                    string k = kids[i];
                    if (string.IsNullOrEmpty(k)) continue;
                    int c;
                    local.TryGetValue(k, out c);
                    local[k] = c + 1;
                }
                foreach (var kv in local) {
                    long prod = (long)multiplier * kv.Value;
                    int added = prod > int.MaxValue ? int.MaxValue : (int)prod;
                    int prev;
                    total.TryGetValue(kv.Key, out prev);
                    long sum = (long)prev + added;
                    total[kv.Key] = sum > int.MaxValue ? int.MaxValue : (int)sum;
                    if (childrenOf.ContainsKey(kv.Key)) {
                        AccumulateAssemblyCounts(kv.Key, added, childrenOf, total, visiting);
                    }
                }
            } finally {
                visiting.Remove(asmPath);
            }
        }

        public static string PairDraftPath(string modelPath) {
            if (string.IsNullOrEmpty(modelPath)) return "";
            try {
                string dft = Path.ChangeExtension(modelPath, ".dft");
                if (File.Exists(dft)) return dft;
            } catch { }
            return "";
        }

        public static string PairModelPathForDraft(string draftPath) {
            if (string.IsNullOrEmpty(draftPath)) return "";
            foreach (string ext in new[] { ".par", ".psm", ".asm" }) {
                try {
                    string candidate = Path.ChangeExtension(draftPath, ext);
                    if (File.Exists(candidate)) return candidate;
                } catch { }
            }
            return "";
        }

        public static bool IsModelExtension(string path) {
            string ext = (Path.GetExtension(path ?? "") ?? "").ToLowerInvariant();
            return ext == ".par" || ext == ".psm" || ext == ".asm";
        }

        // 安全遍历目录内的三维模型（支持可选递归子文件夹）：
        // 跳过隐藏/系统/符号链接目录、临时锁文件（~*），并自动跳过已导出的《加工件清单》成品目录防止重复扫入。
        public static List<string> ScanFolderModels(string rootFolder, bool recursive) {
            var results = new List<string>();
            if (string.IsNullOrEmpty(rootFolder) || !Directory.Exists(rootFolder)) return results;

            string rootFull;
            try { rootFull = Path.GetFullPath(rootFolder.TrimEnd('\\', '/')); }
            catch { rootFull = rootFolder; }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(rootFull);

            while (stack.Count > 0) {
                string dir = stack.Pop();
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { continue; }

                foreach (string f in files) {
                    if (!IsModelExtension(f)) continue;
                    string fn = Path.GetFileName(f) ?? "";
                    if (fn.Length == 0 || fn[0] == '~') continue;
                    string full = f;
                    try { full = Path.GetFullPath(f); } catch { }
                    if (seen.Add(full)) results.Add(full);
                }

                if (!recursive) continue;

                string[] subdirs;
                try { subdirs = Directory.GetDirectories(dir); }
                catch { continue; }
                Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);
                for (int i = subdirs.Length - 1; i >= 0; i--) {
                    string sub = subdirs[i];
                    if (ShouldSkipScanSubdir(sub)) continue;
                    stack.Push(sub);
                }
            }

            results.Sort((a, b) => {
                string ra = RelativeSubFolder(rootFull, a);
                string rb = RelativeSubFolder(rootFull, b);
                int c = StringComparer.OrdinalIgnoreCase.Compare(ra, rb);
                if (c != 0) return c;
                return StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(a), Path.GetFileName(b));
            });
            return results;
        }

        static bool ShouldSkipScanSubdir(string sub) {
            try {
                var attr = File.GetAttributes(sub);
                if ((attr & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) return true;
                string name = Path.GetFileName(sub.TrimEnd('\\', '/')) ?? "";
                if (name.Length == 0 || name[0] == '.') return true;
                // 跳过同目录下之前导出的清单成品目录（目录名含「加工件清单」且里面已有清单 .xlsx），避免重复扫出同一批零件
                if (name.IndexOf("加工件清单", StringComparison.Ordinal) >= 0) {
                    try {
                        if (Directory.GetFiles(sub, "*加工件清单*.xlsx").Length > 0) return true;
                    } catch { }
                }
            } catch {
                return true;
            }
            return false;
        }

        public static string RelativeSubFolder(string rootFolder, string filePath) {
            if (string.IsNullOrEmpty(rootFolder) || string.IsNullOrEmpty(filePath)) return "";
            try {
                string root = Path.GetFullPath(rootFolder.TrimEnd('\\', '/'));
                string dir = Path.GetFullPath((Path.GetDirectoryName(filePath) ?? "").TrimEnd('\\', '/'));
                if (string.Equals(root, dir, StringComparison.OrdinalIgnoreCase)) return "";
                string prefix = root + Path.DirectorySeparatorChar;
                if (dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return dir.Substring(prefix.Length);
            } catch { }
            return "";
        }

        // 从候选模型列表里推断主项目号：优先按「有同名 .dft 的文件」里出现最多的项目号，避免深层参考件带偏主项目
        public static string PickTopProject(IEnumerable<string> modelFiles) {
            if (modelFiles == null) return "";
            var all = modelFiles.ToList();
            var withDft = MostCommon(all.Where(f => PairDraftPath(f).Length > 0).Select(f => ExtractProjectCode(Path.GetFileNameWithoutExtension(f))));
            if (withDft.Length > 0) return withDft;
            return MostCommon(all.Select(f => ExtractProjectCode(Path.GetFileNameWithoutExtension(f))));
        }

        // ---- 表头自动推断 ----
        public static void InferHeader(IList<BomItem> items, string sourcePath, BomHeader header) {
            if (header == null) return;
            var active = items == null ? new List<BomItem>() : items.Where(i => i.Selected).ToList();
            if (active.Count == 0 && items != null) active = items.ToList();

            // 1. 项目编号（从图号提取，取出现最多的）
            var proj = MostCommon(active.Select(i => ExtractProjectCode(i.DrawingNo)));
            if (proj.Length > 0) header.ProjectCode = proj;

            // 2. 机构号（图号去掉最后一段序号，例如 SK26.01-SD-15-009 -> SK26.01-SD-15）
            var mech = MostCommon(active.Select(i => ExtractMechanismNo(i.DrawingNo)));
            if (mech.Length > 0) header.MechanismNo = mech;

            // 3. 项目名称（从零件属性「项目名称」提取）
            var rawProjName = MostCommon(active.Select(i => i.ProjectNameHint));
            if (rawProjName.Length > 0) {
                string cleaned = rawProjName;
                if (header.ProjectCode.Length > 0 && cleaned.StartsWith(header.ProjectCode, StringComparison.OrdinalIgnoreCase)) {
                    cleaned = cleaned.Substring(header.ProjectCode.Length).TrimStart('-', '_', ' ', '—');
                }
                if (cleaned.Length > 0) header.ProjectName = cleaned;
            }

            // 4. 工程师姓名（从零件属性「设计」/「作者」提取）
            var eng = MostCommon(active.Select(i => i.DesignerHint));
            if (eng.Length > 0) header.EngineerName = eng;

            // 5. 清单名称（来自源装配名或源文件夹名）
            if (!string.IsNullOrEmpty(sourcePath)) {
                string label = "";
                try {
                    if (Directory.Exists(sourcePath)) label = Path.GetFileName(sourcePath.TrimEnd('\\', '/'));
                    else label = Path.GetFileNameWithoutExtension(sourcePath);
                } catch { }
                if (!string.IsNullOrEmpty(label) && !HasCompanyDrawingNumber(label)) {
                    header.ListTitle = label;
                } else if (string.IsNullOrEmpty(header.ListTitle) && !string.IsNullOrEmpty(label)) {
                    header.ListTitle = label;
                }
            }
        }

        public static string ExtractMechanismNo(string drawingNo) {
            string s = (drawingNo ?? "").Trim();
            if (s.Length == 0) return "";
            int lastDash = s.LastIndexOf('-');
            if (lastDash <= 0) return "";
            string prefix = s.Substring(0, lastDash);
            // 至少包含一个 '-'（如 SK26.01-SD-15）
            return prefix.IndexOf('-') > 0 ? prefix : "";
        }

        static string MostCommon(IEnumerable<string> values) {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string best = ""; int bestCount = 0;
            foreach (string raw in values) {
                string s = (raw ?? "").Trim();
                if (s.Length == 0) continue;
                int c; counts.TryGetValue(s, out c); c++; counts[s] = c;
                if (c > bestCount) { bestCount = c; best = s; }
            }
            return best;
        }

        // ---- 标准命名 ----
        // 文件夹：SK26.01-C10-01-加工件清单（按钮盒支架）-苏英治-20261121
        public static string SuggestFolderName(BomHeader h) {
            if (h == null) return "加工件清单-" + DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var parts = new List<string>();
            AddIfNonEmpty(parts, h.ProjectCode);
            AddIfNonEmpty(parts, h.StationNo);
            AddIfNonEmpty(parts, h.SequenceNo);
            string title = "加工件清单" + (string.IsNullOrWhiteSpace(h.ListTitle) ? "" : "（" + h.ListTitle.Trim() + "）");
            parts.Add(title);
            AddIfNonEmpty(parts, h.EngineerName);
            parts.Add(h.IssueDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            return SanitizeFileName(string.Join("-", parts.ToArray()));
        }

        // 加工件清单表格：SK26.01-C10-01-加工件清单（线缆架子）-苏英治-20261210.xlsx（与标准清单文件夹同名）
        public static string SuggestListFileName(BomHeader h) {
            return SuggestFolderName(h) + ".xlsx";
        }

        public static List<BomItem> FilterCodeRequestItems(IList<BomItem> items) {
            var list = new List<BomItem>();
            if (items == null) return list;
            for (int i = 0; i < items.Count; i++) {
                var it = items[i];
                if (it != null && it.Selected && it.IncludeInCodeRequest) list.Add(it);
            }
            return list;
        }

        public static string SuggestCodeFileName() {
            return "编码申请-加工件.xlsx";
        }

        public static string DefaultOutputBaseDir(string sourceDir) {
            string parent = "";
            try {
                if (!string.IsNullOrEmpty(sourceDir)) {
                    string full = Path.GetFullPath(sourceDir.TrimEnd('\\', '/'));
                    string up = Path.GetDirectoryName(full);
                    parent = !string.IsNullOrEmpty(up) ? up : full;
                }
            } catch { }
            if (string.IsNullOrEmpty(parent)) {
                parent = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }
            return parent;
        }

        public static string SuggestOutputFolder(string baseDir, BomHeader h) {
            string folderName = SuggestFolderName(h);
            string parent = NormalizeDirPath(baseDir);
            if (string.IsNullOrEmpty(parent)) {
                parent = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }
            return Path.Combine(parent, folderName);
        }

        public static string SuggestDefaultOutputFolder(string sourceDir, BomHeader h) {
            return SuggestOutputFolder(DefaultOutputBaseDir(sourceDir), h);
        }

        // 「浏览…」选中目录后自动拼接标准格式子目录名（避免选中文件夹就丢失标准命名格式）：
        //   · 若选中的目录本身末尾名已经等于当前标准名，则不重复套娃，把其父目录记为基准目录；
        //   · 否则把选中目录作为父目录，在其下自动拼出「项目编号-工位号-单号-加工件清单（名称）-工程师-日期」。
        public static string ResolveBrowsedOutputFolder(string pickedDir, BomHeader h, out string resolvedBaseDir) {
            string norm = NormalizeDirPath(pickedDir);
            string stdName = SuggestFolderName(h);
            if (string.IsNullOrEmpty(norm)) {
                resolvedBaseDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                return Path.Combine(resolvedBaseDir, stdName);
            }
            string leaf = SafeLeafName(norm);
            string parent = SafeParentDir(norm);
            if (!string.IsNullOrEmpty(parent) && string.Equals(leaf, stdName, StringComparison.OrdinalIgnoreCase)) {
                resolvedBaseDir = parent;
                return Path.Combine(parent, stdName);
            }
            resolvedBaseDir = norm;
            return Path.Combine(norm, stdName);
        }

        // 「标准命名」按钮：在尽量保留用户选定父目录的前提下，一键恢复标准清单目录名并重新开启表头联动。
        public static string RestoreStandardOutputFolder(string currentOutput, string currentBaseDir, string sourceDir, BomHeader h, Func<string, bool> dirExists, out string resolvedBaseDir) {
            if (dirExists == null) dirExists = Directory.Exists;
            string cur = NormalizeDirPath(currentOutput);
            string baseDir = NormalizeDirPath(currentBaseDir);
            resolvedBaseDir = "";

            if (!string.IsNullOrEmpty(cur)) {
                string parent = SafeParentDir(cur);
                string leaf = SafeLeafName(cur);
                if (string.IsNullOrEmpty(parent)) {
                    // 盘符根目录（如 D:\）直接作为基准父目录
                    resolvedBaseDir = cur;
                } else if (!string.IsNullOrEmpty(baseDir) &&
                           (string.Equals(cur, baseDir, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(parent, baseDir, StringComparison.OrdinalIgnoreCase))) {
                    // 当前路径就是选定父目录或其直接子目录，保留父目录、仅重算标准目录名
                    resolvedBaseDir = baseDir;
                } else if (leaf.IndexOf("清单", StringComparison.Ordinal) >= 0) {
                    // 末尾本身就是旧清单目录名：回退到其父目录再按最新表头重算，防止套娃
                    resolvedBaseDir = parent;
                } else {
                    bool exists = false;
                    try { exists = dirExists(cur); } catch { }
                    // 若用户粘贴/选中了一个已存在的普通目录，在该目录下生成标准目录；若末尾是不存在的自定义子目录名，则保留其父目录并替换为标准名
                    resolvedBaseDir = exists ? cur : parent;
                }
            }

            if (string.IsNullOrEmpty(resolvedBaseDir)) {
                resolvedBaseDir = !string.IsNullOrEmpty(baseDir) ? baseDir : DefaultOutputBaseDir(sourceDir);
            }
            return SuggestOutputFolder(resolvedBaseDir, h);
        }

        static string NormalizeDirPath(string path) {
            string s = (path ?? "").Trim();
            if (s.Length == 0) return "";
            try {
                string root = Path.GetPathRoot(s) ?? "";
                string trimmed = s.TrimEnd('\\', '/');
                if (trimmed.Length == 0) return root;
                if (root.Length > 0 && string.Equals(trimmed + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)) {
                    return root;
                }
                return trimmed;
            } catch {
                return s.TrimEnd('\\', '/');
            }
        }

        static string SafeLeafName(string normalizedPath) {
            if (string.IsNullOrEmpty(normalizedPath)) return "";
            try { return Path.GetFileName(normalizedPath.TrimEnd('\\', '/')) ?? ""; }
            catch { return ""; }
        }

        static string SafeParentDir(string normalizedPath) {
            if (string.IsNullOrEmpty(normalizedPath)) return "";
            try {
                string trimmed = normalizedPath.TrimEnd('\\', '/');
                string root = Path.GetPathRoot(normalizedPath) ?? "";
                if (root.Length > 0 && string.Equals(trimmed + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)) {
                    return "";
                }
                return Path.GetDirectoryName(trimmed) ?? "";
            } catch {
                return "";
            }
        }

        static void AddIfNonEmpty(List<string> list, string value) {
            string s = (value ?? "").Trim();
            if (s.Length > 0) list.Add(s);
        }

        public static string SanitizeFileName(string name) {
            string s = (name ?? "").Trim();
            if (s.Length == 0) return "未命名";
            char[] bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            }
            return sb.ToString().Trim().TrimEnd('.');
        }

        // ---- 导出前校验 ----
        public static List<BomIssue> Validate(IList<BomItem> items, BomOptions options) {
            var issues = new List<BomIssue>();
            var selected = items == null ? new List<BomItem>() : items.Where(i => i.Selected).ToList();
            if (selected.Count == 0) {
                issues.Add(new BomIssue { Blocking = true, Message = "没有勾选要出清单的零件。" });
                return issues;
            }
            var seenDrawings = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase);
            bool needDraft = options != null && (options.IncludeDraft || options.IncludeDwg || options.IncludeJpg || options.IncludePdf);
            foreach (var item in selected) {
                string dno = (item.DrawingNo ?? "").Trim();
                if (dno.Length == 0) {
                    issues.Add(new BomIssue { Blocking = true, Item = item, Message = item.ModelFileName + "：图号为空（无法命名导出的文件）" });
                } else {
                    string safe = SanitizeFileName(dno);
                    if (seenDrawings.ContainsKey(safe)) {
                        issues.Add(new BomIssue { Blocking = true, Item = item, Message = "图号重复：" + dno + "（导出文件会互相覆盖）" });
                    } else {
                        seenDrawings[safe] = item;
                    }
                    if (!string.IsNullOrEmpty(item.ModelPath)) {
                        string modelBase = "";
                        try { modelBase = Path.GetFileNameWithoutExtension(item.ModelPath ?? "") ?? ""; } catch { }
                        if (modelBase.Length > 0 && !string.Equals(safe, modelBase, StringComparison.OrdinalIgnoreCase)) {
                            issues.Add(new BomIssue {
                                Blocking = false,
                                Item = item,
                                Message = item.ModelFileName + "：图号「" + dno + "」与当前文件名「" + modelBase + "」不一致（导出文件将按图号命名；如含 .dft 建议先同步图号或改名）"
                            });
                        }
                    }
                }
                if (string.IsNullOrWhiteSpace(item.PartName)) {
                    issues.Add(new BomIssue { Blocking = false, Item = item, Message = (dno.Length > 0 ? dno : item.ModelFileName) + "：零件名称为空" });
                }
                if (string.IsNullOrWhiteSpace(item.Material)) {
                    issues.Add(new BomIssue { Blocking = false, Item = item, Message = (dno.Length > 0 ? dno : item.ModelFileName) + "：材料为空" });
                }
                if (!string.IsNullOrEmpty(item.QuantityInvalid)) {
                    issues.Add(new BomIssue { Blocking = true, Item = item, Message = (dno.Length > 0 ? dno : item.ModelFileName) + "：数量「" + item.QuantityInvalid + "」无效（请填大于 0 的整数，或直接留空）" });
                } else if (!item.QuantityBlank && item.Quantity <= 0) {
                    issues.Add(new BomIssue { Blocking = true, Item = item, Message = (dno.Length > 0 ? dno : item.ModelFileName) + "：数量必须大于 0（如需留空请清空单元格）" });
                }
                if (item.Category < 1 || item.Category > 8) {
                    issues.Add(new BomIssue { Blocking = true, Item = item, Message = (dno.Length > 0 ? dno : item.ModelFileName) + "：八大类类别必须是 1～8" });
                }
                if (needDraft && !item.HasDraft) {
                    issues.Add(new BomIssue { Blocking = false, Item = item, Message = (dno.Length > 0 ? dno : item.ModelFileName) + "：缺少同名工程图（.dft），将跳过 .dft/.dwg/.jpg/.pdf" });
                }
            }
            if (options != null && options.IncludeCodeRequest && FilterCodeRequestItems(selected).Count == 0) {
                issues.Add(new BomIssue { Blocking = false, Message = "已勾选「生成编码申请表」，但所有勾选零件均未勾选「编码申请」，本次将跳过生成《编码申请-加工件.xlsx》" });
            }
            return issues;
        }
    }
}
