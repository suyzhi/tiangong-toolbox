using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TianGongCadSuite {
    // 一键出图（Wave 4）个人绘图规范与工艺自查纯逻辑引擎（参考 CQHQC/my-cad-standards）：
    //   1. 材料大类与零件工艺类别识别（机加小件 / 大底板 / 轴销 / 薄钣金 / 厚钣金 / 焊接骨架 / 铝型材 / 非金属 / 装配）；
    //   2. 剖切字母 / 形位公差基准字母 / 向视图字母全局防重名分配器，以及局部放大罗马数字命名（I / II / III）；
    //   3. 跨距与材料感知的公差门控（非金属放宽至 f8 / 跳过金属级 0.03、超长底板 >1500mm 禁盲标 TP 0.03、钣金不盲标 H7）；
    //   4. 盲螺纹孔退刀余量、铝件 1.8d~2.0d 有效旋合深、非金属镶牙套与孔底剩余壁厚自查；
    //   5. 材料 × 热处理 × 表面处理自洽性审计（Cr12MoV 禁常规化学镀镍、65Mn 禁 HRC58-62、SUS303 禁焊接、电泳禁精密配合等）；
    //   6. 钣金薄板（t≤2mm）防误套「未注倒角 C1」、承重厚板（t≥4mm）防刨槽折弯（R_i < 0.8t）红线审计；
    //   7. 按零件大类生成无脏数据的技术要求与焊接件「焊高对照表」，支持 -A/-B 版本替换与 -G1/-G2 追加工识别；
    //   8. 图面交付第一层自动门禁（属性断链「错误: 没有参考」、本机绝对路径泄露、跨类残留脏词拦截）。
    // 纯逻辑，不依赖 CAD / WinForms，全部在 tests/pure 与 PanelTests 中离线验证。

    public enum DrawingMaterialFamily {
        Unknown,
        CarbonSteel,
        ToolSteel,
        SpringSteel,
        StainlessSteel,
        FreeCutStainless,
        Aluminum,
        AluminumProfile,
        CopperAlloy,
        NonMetal
    }

    public enum DrawingProcessCategory {
        MachinedSmall,
        MachinedLargePlate,
        ShaftOrPin,
        SheetMetalThin,
        SheetMetalStandard,
        SheetMetalHeavy,
        Weldment,
        AluminumProfileSingle,
        AluminumProfileFrame,
        NonMetal,
        Assembly
    }

    public enum DrawingRevisionKind {
        None,
        VersionReplace,
        Rework
    }

    public enum AssemblyDrawingRole {
        BomAssembly,
        AluminumProfileFrame,
        WeldmentFrame
    }

    public sealed class AssemblyFrameFacts {
        public string FileStem = "";
        public string PartName = "";
        public string Category8 = "";
        public string Material = "";
        public string SurfaceTreatment = "";
        public string HeatTreatment = "";
        public int StructuralFrameCount;
        public int TotalLeafCount;
        public int AluProfileLeafCount;
        public int SteelTubeLeafCount;
        public int WeldPlateOrBlockLeafCount;
        public int InternalSubPieceLeafCount;
        public int ParentSubPieceLeafCount;
        public int StandardOrVendorLeafCount;
        public int DistinctOtherProjectPartCount;
        public int DistinctOtherProjectSubAsmCount;
        public readonly List<string> AluSectionTokens = new List<string>();
        public readonly List<string> SteelSectionTokens = new List<string>();
        public readonly List<string> ChildMaterials = new List<string>();
    }

    public sealed class DrawingRevisionInfo {
        public DrawingRevisionKind Kind = DrawingRevisionKind.None;
        public string Tag = "";
        public string Note = "";
    }

    public sealed class DrawingMeta {
        public string FileStem = "";
        public string PartName = "";
        public string Material = "";
        public string SurfaceTreatment = "";
        public string HeatTreatment = "";
        public string DrawingNumber = "";
    }

    public sealed class PinTolerancePolicy {
        public bool ApplyFit = true;
        public string FitClass = DrawingTolerance.PinFit;
        public bool ApplyPosition = true;
        public string PositionTolMm = "0.03";
        public bool ApplyRoughness = true;
        public string WarningNote = "";
    }

    // 剖面 / 基准 / 向视图字母全局防重名分配器（遵循 GB/T 4458.1 与 GB/T 1182，自动避开 I / O / Q，基准同时避开 X）
    public sealed class DrawingLetterAllocator {
        readonly HashSet<char> used = new HashSet<char>();
        static readonly char[] ForbiddenView = { 'I', 'O', 'Q' };
        static readonly char[] ForbiddenDatum = { 'I', 'O', 'Q', 'X' };

        public void Reserve(string letter){
            if (string.IsNullOrEmpty(letter)) return;
            foreach (char raw in letter.Trim().ToUpperInvariant()) {
                if (raw >= 'A' && raw <= 'Z') { used.Add(raw); break; }
            }
        }

        public bool IsUsed(string letter){
            if (string.IsNullOrEmpty(letter)) return false;
            char c = char.ToUpperInvariant(letter.Trim()[0]);
            return used.Contains(c);
        }

        public string AllocateDatum(){
            return AllocateNext(ForbiddenDatum);
        }

        public string AllocateAuxiliaryView(){
            return AllocateNext(ForbiddenView);
        }

        string AllocateNext(char[] forbidden){
            for (char c = 'A'; c <= 'Z'; c++) {
                if (used.Contains(c)) continue;
                bool bad = false;
                for (int i = 0; i < forbidden.Length; i++) if (forbidden[i] == c) { bad = true; break; }
                if (bad) continue;
                used.Add(c);
                return c.ToString();
            }
            return "Z";
        }

        public static string RomanNumeral(int index1Based){
            switch (index1Based) {
                case 1: return "I";
                case 2: return "II";
                case 3: return "III";
                case 4: return "IV";
                case 5: return "V";
                case 6: return "VI";
                case 7: return "VII";
                case 8: return "VIII";
                default: return index1Based.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    public static class DrawingStandardsRules {
        // ---- 材料大类识别正则（ASCII 牌号使用负向前后瞻避免被中文 \w 破坏） ----
        static readonly Regex ReToolSteel = new Regex(@"(?<![A-Za-z0-9])(?:Cr12MoV|Cr12|SKD11|GCr15|SUJ2|1\.2379|1\.2080|1\.3505|D2|X153CrMoV12)(?![A-Za-z0-9])|模具钢|轴承钢", RegexOptions.IgnoreCase);
        static readonly Regex ReSpringSteel = new Regex(@"(?<![A-Za-z0-9])(?:65Mn|60Si2Mn|66Mn4|50CrVA)(?![A-Za-z0-9])|弹簧钢", RegexOptions.IgnoreCase);
        static readonly Regex ReFreeCutStainless = new Regex(@"(?<![A-Za-z0-9])(?:SUS303|303|1\.4305|Y1Cr18Ni9)(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
        static readonly Regex ReStainless = new Regex(@"(?<![A-Za-z0-9])(?:SUS304|SUS316L?|SUS201|304|316L?|201|4Cr13|440C|1\.4301|1\.4401|1\.4404|1\.4031)(?![A-Za-z0-9])|不锈钢", RegexOptions.IgnoreCase);
        static readonly Regex ReAluminumProfile = new Regex(@"(?:6063|铝型材|欧标型材|工业型材|角铝|自制铝型材|槽铝)", RegexOptions.IgnoreCase);
        static readonly Regex ReAluminum = new Regex(@"(?<![A-Za-z0-9])(?:5083|6061|7075|6082|2024|AL\d*|A5083|A6061|A7075)(?![A-Za-z0-9])|铝合金|铝板|耐磨铝|精铣铝|纯铝", RegexOptions.IgnoreCase);
        static readonly Regex ReCopper = new Regex(@"黄铜|紫铜|青铜|铍铜|(?<![A-Za-z0-9])(?:H62|H59|T2|CuZn|QSn|QAl)(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
        static readonly Regex ReNonMetal = new Regex(@"(?:POM|赛钢|聚甲醛|PA6G?|PA66|PA12|尼龙|NYLON|MC尼龙|优力胶|聚氨酯|PUA\d*|(?<![A-Za-z0-9])(?:PU|PUR|PC|PVC|PTFE|PEEK|ABS|PP|PE|PMMA|FR-?4)(?![A-Za-z0-9])|特氟龙|四氟|电木|胶木|玻纤|合成石|有机玻璃|亚克力|聚碳酸酯|耐力板|防静电板|绝缘板|UHMW|橡胶|硅胶|陶瓷)", RegexOptions.IgnoreCase);
        static readonly Regex ReCarbonSteel = new Regex(@"(?:Q235|Q345|Q355|45#|#45|(?<![A-Za-z0-9])(?:C45|S45C|S235[A-Z0-9]*|S355[A-Z0-9]*|40Cr|35CrMo|42CrMo|20CrNiMo|16MnCr5|P20|SPCC|SGCC|SECC|ST12|DC01|A3)(?![A-Za-z0-9])|碳钢|合金钢|冷轧板|热轧板|方管|方通|矩管|槽钢|角钢|工字钢|扁钢)", RegexOptions.IgnoreCase);

        static readonly Regex ReWeldHint = new Regex(@"(?:焊接|焊件|焊合|焊架|拼焊|焊框|焊座|焊成|焊接骨架|机架|底座架|方管|方通|矩管|槽钢|角钢)", RegexOptions.IgnoreCase);
        static readonly Regex ReAluProfileMember = new Regex(@"(?:\\Frames\\.*铝型材|铝型材|欧标型材|工业型材|6063|HFS|NFSL|G408|(?<![0-9])(?:20|30|40|45|50|60|80|90|100)\s*[xX×*]\s*(?:20|30|40|45|50|60|80|90|100|120|160)(?!\s*[xX×*]\s*[0-9])|(?<![0-9])(?:2020|2040|3030|3060|4040|4080|4545|4590|5050|6060|8080|80160)(?![0-9]))", RegexOptions.IgnoreCase);
        static readonly Regex ReSteelTubeMember = new Regex(@"(?:\\Frames\\.*型钢|方形型钢|矩形型钢|圆管|方管|方通|矩管|槽钢|角钢|工字钢|H型钢|扁钢|(?<![0-9])(?:20|25|30|40|50|60|80|100|120|140|150|160|200)\s*[xX×*]\s*(?:20|25|30|40|50|60|80|100|120|140|150|160|200)\s*[xX×*]\s*[1-9][0-9]?(?:\.[0-9]+)?(?![0-9]))", RegexOptions.IgnoreCase);
        static readonly Regex ReExplicitSteelSectionNoun = new Regex(@"(?:\\Frames\\.*(?:型钢|方管|圆管)|方形型钢|矩形型钢|圆管|方管|方通|矩管|矩形管|槽钢|角钢|工字钢|H型钢|扁钢)", RegexOptions.IgnoreCase);
        static readonly Regex RePlateOrBlockNoun = new Regex(@"(?:底板|顶板|安装板|筋板|角撑板|肋板|封板|端板|立板|侧板|盖板|垫板|耳板|连接板|法兰|垫片|定位块|垫块|plate|gusset)", RegexOptions.IgnoreCase);
        static readonly Regex ReStandardHardwareStem = new Regex(@"^(?:SKSD-|GB|ISO|DIN|JIS|ANSI|JB|HG|YB|Misumi|米思米|标准件)", RegexOptions.IgnoreCase);
        static readonly Regex ReProjectPartCode = new Regex(@"^[A-Za-z]{2,}[0-9]{2}[A-Za-z0-9._\-]*-[0-9]{2,}(?:-[0-9]{2,}[A-Za-z]?)+$", RegexOptions.IgnoreCase);
        static readonly Regex ReTopAssemblyStem = new Regex(@"-(?:00|000)[A-Za-z]?$", RegexOptions.IgnoreCase);
        static readonly Regex ReTrueBomAssemblyTitle = new Regex(@"(?:总装|总成|装配图|工位装配|工位总成|整机|流水线|工作站|专机总成)", RegexOptions.IgnoreCase);
        static readonly Regex ReMechanismAssemblyTitle = new Regex(@"(?:焊接小车|机械手|移载机构|翻转机构|举升机构|升降机构|输送机|滚筒线|倍速链|顶升机构|压装机构|旋转机构|滑台组件|夹爪组件|气缸组件|电机组件|模组总成|工位(?![架框栏罩座台梯])|工作单元)", RegexOptions.IgnoreCase);
        static readonly Regex ReWeldableStructuralSteel = new Regex(@"(?:Q235|Q345|Q355|(?<![A-Za-z0-9])(?:S235[A-Z0-9]*|S355[A-Z0-9]*|SUS304|SUS316L?|304|316L?|SPCC|SGCC|SECC|ST12|DC01|A3|20#|16Mn)(?![A-Za-z0-9])|碳钢|冷轧板|热轧板|不锈钢|方管|方通|矩管|槽钢|角钢|工字钢|扁钢)", RegexOptions.IgnoreCase);
        static readonly Regex ReAluFrameTitle = new Regex(@"(?:型材架|型材框|型材支架|型材机架|型材底座|铝型材|围栏|护栏|防护栏|安全门框|线槽架|线缆架)", RegexOptions.IgnoreCase);
        static readonly Regex ReFrameNounTitle = new Regex(@"(?:架|框|栏|护罩|底座|立柱|横梁)", RegexOptions.IgnoreCase);
        static readonly Regex ReExplicitWeldTitle = new Regex(@"(?:焊接架|焊接框|焊接骨架|焊接底座|焊接机架|焊接支架|焊接立柱|焊接横梁|焊接平台|焊接底盘|焊接件|焊件|焊架|拼焊|焊框|焊座|焊合|焊成|方管架|方管支架|矩管架|型钢架|焊接(?!小车|工位|工作站|流水线|线体|专机|设备|整机))", RegexOptions.IgnoreCase);
        static readonly Regex ReInternalSubPieceSuffix = new Regex(@"^(?:[0-9]{1,3}[A-Za-z]?|[Pp件][0-9]{1,3}|[\u4e00-\u9fa5A-Za-z0-9_]*?(?:板|管|块|筋|柱|梁|件|座)[0-9]*)$", RegexOptions.IgnoreCase);
        static readonly Regex ReSection3D = new Regex(@"(?<![0-9])(?<a>[1-9][0-9]{1,2})\s*[xX×*]\s*(?<b>[1-9][0-9]{1,2})\s*[xX×*]\s*(?<t>[1-9][0-9]?(?:\.[0-9]+)?)(?![0-9])");
        static readonly Regex ReSquareTubeShort = new Regex(@"(?<![0-9])(?<a>20|25|30|40|50|60|70|80|90|100|120|140|150|160|200)\s*[xX×*]\s*(?<t>[1-9](?:\.[0-9]+)?)(?![0-9xX×*])");
        static readonly Regex ReSection2D = new Regex(@"(?<![0-9])(?<a>20|30|40|45|50|60|80|90|100)\s*[xX×*]\s*(?<b>20|30|40|45|50|60|80|90|100|120|160)(?![0-9xX×*])");
        static readonly Regex ReSectionCompact = new Regex(@"(?<![0-9])(?<ab>2020|2040|3030|3060|4040|4080|4545|4590|5050|6060|8080)(?![0-9])");
        static readonly Regex ReRevReplace = new Regex(@"-(?<ver>[A-Z])$", RegexOptions.IgnoreCase);
        static readonly Regex ReRework = new Regex(@"-(?<rev>G\d+)$", RegexOptions.IgnoreCase);
        static readonly Regex ReMetricThread = new Regex(@"^M(?<nom>\d+(?:\.\d+)?)(?:\s*[xX×*]\s*(?<pitch>\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase);
        static readonly Regex ReHrcNumber = new Regex(@"HRC\s*(?<lo>\d+(?:\.\d+)?)(?:\s*[-~～]\s*(?<hi>\d+(?:\.\d+)?))?", RegexOptions.IgnoreCase);
        static readonly Regex ReLocalPathLeak = new Regex(@"(?:[A-Za-z]:\\[^\s]{2,}|\\\\[A-Za-z0-9_.\-]+\\[^\s]{2,})");
        static readonly Regex ReAsmMaterialFormula = new Regex(@"%\{(?:材料|Material|pset\s*=\s*4\s*,?\s*pid\s*=\s*3)\|(?<scope>R\d*|G|GP)\}", RegexOptions.IgnoreCase);

        // 标准焊接件焊高对照表（来源：焊接件-焊高对照与工艺要求.md / 绘图规范.md §6）
        public static readonly string[][] WeldHeightTableRows = {
            new[] { "3", "2" },
            new[] { "4–5", "3" },
            new[] { "6–9", "4" },
            new[] { "10–14", "5" },
            new[] { "15–25", "6" }
        };

        // 1. 材料大类识别
        public static DrawingMaterialFamily ClassifyMaterial(string material, string partName = ""){
            string m = (material ?? "").Trim();
            string n = (partName ?? "").Trim();
            if (m.Length > 0) {
                if (ReToolSteel.IsMatch(m)) return DrawingMaterialFamily.ToolSteel;
                if (ReSpringSteel.IsMatch(m)) return DrawingMaterialFamily.SpringSteel;
                if (ReFreeCutStainless.IsMatch(m)) return DrawingMaterialFamily.FreeCutStainless;
                if (ReStainless.IsMatch(m)) return DrawingMaterialFamily.StainlessSteel;
                if (ReAluminumProfile.IsMatch(m)) return DrawingMaterialFamily.AluminumProfile;
                if (ReAluminum.IsMatch(m)) return DrawingMaterialFamily.Aluminum;
                if (ReCopper.IsMatch(m)) return DrawingMaterialFamily.CopperAlloy;
                if (ReNonMetal.IsMatch(m)) return DrawingMaterialFamily.NonMetal;
                if (ReCarbonSteel.IsMatch(m)) return DrawingMaterialFamily.CarbonSteel;
            }
            if (n.Length > 0) {
                if (ReAluminumProfile.IsMatch(n)) return DrawingMaterialFamily.AluminumProfile;
                if (ReNonMetal.IsMatch(n)) return DrawingMaterialFamily.NonMetal;
            }
            return DrawingMaterialFamily.Unknown;
        }

        // 2. 按零件几何、材料与命名判定工艺大类（严格对齐《工程图-按零件类型出图要点.md》）
        public static DrawingProcessCategory ClassifyProcess(ModelFacts facts, DrawingMeta meta, bool isAssembly = false){
            if (isAssembly) return DrawingProcessCategory.Assembly;
            string name = ((meta != null ? meta.PartName : "") + " " + (meta != null ? meta.FileStem : "")).Trim();
            string matStr = meta != null ? (meta.Material ?? "") : "";
            var mat = ClassifyMaterial(matStr, name);

            double minMm = 0, maxMm = 0, midMm = 0;
            if (facts != null && facts.Size != null && facts.Size.Length >= 3) {
                var sorted = new[] { facts.Size[0] * 1000.0, facts.Size[1] * 1000.0, facts.Size[2] * 1000.0 };
                Array.Sort(sorted);
                minMm = sorted[0]; midMm = sorted[1]; maxMm = sorted[2];
            }
            double sheetT = (facts != null && facts.SheetThicknessMm > 0.05) ? facts.SheetThicknessMm : minMm;

            if (facts != null && facts.PartKind == DrawingPartKind.ProfileSingle) {
                return DrawingProcessCategory.AluminumProfileSingle;
            }
            if (facts != null && facts.PartKind == DrawingPartKind.ProfileFrame) {
                if (mat == DrawingMaterialFamily.AluminumProfile || mat == DrawingMaterialFamily.Aluminum)
                    return DrawingProcessCategory.AluminumProfileFrame;
                if (mat == DrawingMaterialFamily.CarbonSteel || mat == DrawingMaterialFamily.StainlessSteel
                    || mat == DrawingMaterialFamily.FreeCutStainless || ReWeldHint.IsMatch(name))
                    return DrawingProcessCategory.Weldment;
                return DrawingProcessCategory.AluminumProfileFrame;
            }
            if (ReWeldHint.IsMatch(name) && mat != DrawingMaterialFamily.NonMetal && mat != DrawingMaterialFamily.AluminumProfile) {
                return DrawingProcessCategory.Weldment;
            }
            if (facts != null && facts.SheetMetal) {
                if (sheetT > 0.05 && sheetT <= 2.05) return DrawingProcessCategory.SheetMetalThin;
                if (sheetT >= 3.95) return DrawingProcessCategory.SheetMetalHeavy;
                return DrawingProcessCategory.SheetMetalStandard;
            }
            if (mat == DrawingMaterialFamily.NonMetal) {
                return DrawingProcessCategory.NonMetal;
            }
            if (facts != null && facts.PartKind == DrawingPartKind.Lathe) {
                return DrawingProcessCategory.ShaftOrPin;
            }
            // 薄激光切割板（非 .psm，但薄板 t ≤ 2mm 且厚度轴向无台阶，平面轮廓内含开口槽/台阶不影响平板属性）
            int minAxis = 0;
            if (facts != null && facts.Size != null && facts.Size.Length >= 3) {
                if (facts.Size[1] < facts.Size[minAxis]) minAxis = 1;
                if (facts.Size[2] < facts.Size[minAxis]) minAxis = 2;
            }
            bool flatAlongThick = facts == null || facts.Steps == null || facts.Steps.Length <= minAxis || facts.Steps[minAxis] <= 2;
            if (minMm > 0.05 && minMm <= 2.05 && midMm >= 15.0 && maxMm >= 20.0 && flatAlongThick) {
                return DrawingProcessCategory.SheetMetalThin;
            }
            // 大底板 / 多孔大板（最长边 ≥ 400mm 且板状，或大尺寸多孔机加板）
            int totalHoles = facts != null && facts.Holes != null ? facts.Holes.Sum() : 0;
            if ((maxMm >= 400.0 && midMm >= 150.0 && minMm <= 80.0) || (maxMm >= 300.0 && totalHoles >= 16)) {
                return DrawingProcessCategory.MachinedLargePlate;
            }
            return DrawingProcessCategory.MachinedSmall;
        }

        public static string ProcessCategoryLabel(DrawingProcessCategory cat){
            switch (cat) {
                case DrawingProcessCategory.MachinedSmall: return "机加小件";
                case DrawingProcessCategory.MachinedLargePlate: return "大底板/多孔板";
                case DrawingProcessCategory.ShaftOrPin: return "轴/销回转件";
                case DrawingProcessCategory.SheetMetalThin: return "薄钣金/激光件";
                case DrawingProcessCategory.SheetMetalStandard: return "钣金折弯件";
                case DrawingProcessCategory.SheetMetalHeavy: return "厚钣金承重件";
                case DrawingProcessCategory.Weldment: return "焊接骨架/焊件";
                case DrawingProcessCategory.AluminumProfileSingle: return "单根铝型材";
                case DrawingProcessCategory.AluminumProfileFrame: return "铝型材框架";
                case DrawingProcessCategory.NonMetal: return "非金属件";
                case DrawingProcessCategory.Assembly: return "装配总图";
                default: return "机加件";
            }
        }

        // 一般未注尺寸公差标准（《绘图规范.md》§3：严格与孔轴极限配合分离，采用现行 GB/T 1804-2000）
        public static string GeneralToleranceSpec(DrawingProcessCategory cat){
            switch (cat) {
                case DrawingProcessCategory.MachinedSmall:
                case DrawingProcessCategory.MachinedLargePlate:
                case DrawingProcessCategory.ShaftOrPin:
                    return "GB/T 1804-2000-m";
                case DrawingProcessCategory.SheetMetalThin:
                case DrawingProcessCategory.SheetMetalStandard:
                case DrawingProcessCategory.SheetMetalHeavy:
                case DrawingProcessCategory.Weldment:
                case DrawingProcessCategory.AluminumProfileSingle:
                case DrawingProcessCategory.AluminumProfileFrame:
                case DrawingProcessCategory.NonMetal:
                    return "GB/T 1804-2000-c（内部机加工孔、槽按 m 级）";
                default:
                    return "GB/T 1804-2000-m";
            }
        }

        // 3. 未注倒角跳过阈值（毫米）：薄板 t≤2mm、铝型材与薄非金属严禁套用「未注倒角 C1」，返回 0 使真实 C 角不被吞掉
        public static double DefaultUndimensionedChamferMm(DrawingProcessCategory cat, string sheetSize, double minThicknessMm){
            if (cat == DrawingProcessCategory.SheetMetalThin
                || cat == DrawingProcessCategory.AluminumProfileSingle
                || cat == DrawingProcessCategory.AluminumProfileFrame)
                return 0.0;
            if (minThicknessMm > 0.05 && minThicknessMm <= 2.05) return 0.0;
            if (cat == DrawingProcessCategory.NonMetal && minThicknessMm > 0.05 && minThicknessMm <= 3.05) return 0.0;
            if (cat == DrawingProcessCategory.ShaftOrPin) return 0.5;
            return string.Equals(sheetSize, "A4", StringComparison.OrdinalIgnoreCase) ? 0.5 : 1.0;
        }

        // 4. 自动中心线屏蔽策略（《绘图规范.md》§2 & §4：型材框架/围栏禁止自动插入中心线/中心符号线）
        public static bool ShouldSuppressAutoCenterMarks(DrawingProcessCategory cat, bool isProfileEndViewWithoutTap = false){
            if (cat == DrawingProcessCategory.AluminumProfileFrame) return true;
            if (cat == DrawingProcessCategory.AluminumProfileSingle && isProfileEndViewWithoutTap) return true;
            return false;
        }

        // 5. 材料与跨距感知的定位销孔公差门控（《公差配合-基孔制优先配合与选型速查.md》§4）
        public static PinTolerancePolicy ResolvePinTolerancePolicy(DrawingProcessCategory cat, DrawingMaterialFamily mat, double groupSpanMm, double partMaxMm){
            if (cat == DrawingProcessCategory.NonMetal || mat == DrawingMaterialFamily.NonMetal) {
                return new PinTolerancePolicy {
                    ApplyFit = false, FitClass = "", ApplyPosition = false, PositionTolMm = "", ApplyRoughness = false,
                    WarningNote = "公差 非金属件已按规范跳过金属级 H7/位置度 Ø0.03（工程塑料热胀/吸湿，常规按 ±0.1~±0.2 控制）"
                };
            }
            if (cat == DrawingProcessCategory.SheetMetalThin
                || cat == DrawingProcessCategory.SheetMetalStandard
                || cat == DrawingProcessCategory.SheetMetalHeavy) {
                return new PinTolerancePolicy {
                    ApplyFit = false, FitClass = "", ApplyPosition = false, PositionTolMm = "", ApplyRoughness = false,
                    WarningNote = "公差 钣金折弯件未自动加 H7/位置度 Ø0.03（精密定位孔请确认是否激光下料后二次机加）"
                };
            }
            if (cat == DrawingProcessCategory.AluminumProfileSingle || cat == DrawingProcessCategory.AluminumProfileFrame) {
                return new PinTolerancePolicy {
                    ApplyFit = false, FitClass = "", ApplyPosition = false, PositionTolMm = "", ApplyRoughness = false,
                    WarningNote = ""
                };
            }
            // 超长底板 / 焊接骨架大跨距红线（>1500mm 严禁盲标 TP 0.03 RFS）
            if (groupSpanMm > 1500.0 || (cat == DrawingProcessCategory.Weldment && partMaxMm > 1200.0)) {
                double spanShow = Math.Round(Math.Max(groupSpanMm, partMaxMm), 0);
                return new PinTolerancePolicy {
                    ApplyFit = true, FitClass = "H8", ApplyPosition = true, PositionTolMm = "0.1", ApplyRoughness = true,
                    WarningNote = "公差 大跨距/焊接结构（跨距约 " + spanShow.ToString("0", CultureInfo.InvariantCulture) + "mm）已避开盲标 ⌖Ø0.03，改用 H8 + 位置度 Ø0.1（建议复核是否改分体可调定位座或现场配打）"
                };
            }
            if (cat == DrawingProcessCategory.Weldment) {
                return new PinTolerancePolicy {
                    ApplyFit = true, FitClass = "H7", ApplyPosition = true, PositionTolMm = "0.05", ApplyRoughness = true,
                    WarningNote = ""
                };
            }
            return new PinTolerancePolicy {
                ApplyFit = true, FitClass = DrawingTolerance.PinFit, ApplyPosition = true, PositionTolMm = "0.03", ApplyRoughness = true,
                WarningNote = ""
            };
        }

        // 非金属回转轴/导向销配合放宽（《公差配合-基孔制优先配合与选型速查.md》§4：PA6G/POM 用 f8 替代 g6）
        public static string AdjustFitForMaterial(string baseFit, DrawingMaterialFamily mat){
            if (string.IsNullOrEmpty(baseFit)) return "";
            if (mat == DrawingMaterialFamily.NonMetal) {
                if (baseFit == "g6" || baseFit == "f7" || baseFit == "h6") return "f8";
                if (baseFit == "k6" || baseFit == "m6") return "";
                if (baseFit == "H7") return "H8";
            }
            return baseFit;
        }

        // 大底板 / 焊接骨架安装基准面平面度参考值（《工程图-按零件类型出图要点.md》：大底板 0.1~0.15，大型焊接骨架 0.15~0.2；小型焊接支架 <400mm 不强塞平面度）
        public static string LargeFaceFlatnessTolMm(DrawingProcessCategory cat, double maxSizeMm){
            if (cat == DrawingProcessCategory.MachinedLargePlate) {
                return maxSizeMm > 1000.0 ? "0.15" : "0.1";
            }
            if (cat == DrawingProcessCategory.Weldment) {
                if (maxSizeMm < 400.0) return "";
                return maxSizeMm > 1200.0 ? "0.2" : "0.15";
            }
            return "";
        }

        // 6. 变更 / 返修文件名识别（《变更返修-版本替换与原件追加工出图做法.md》）
        // 严格只匹配末尾独立连字符后缀 -A/-B/-C 或 -G1/-G2，绝不误判类似 SK26.01-OK310-02-01A 的常规流水号
        public static DrawingRevisionInfo DetectRevision(string fileStem){
            var info = new DrawingRevisionInfo();
            string s = (fileStem ?? "").Trim();
            if (s.Length < 4) return info;
            var mg = ReRework.Match(s);
            if (mg.Success) {
                info.Kind = DrawingRevisionKind.Rework;
                info.Tag = "-" + mg.Groups["rev"].Value.ToUpperInvariant();
                info.Note = "返修核查 识别为原件追加工/返修图（" + info.Tag + "），请确认已醒目标注「原件追加工」内容、既有基准边与返修数量";
                return info;
            }
            var mv = ReRevReplace.Match(s);
            if (mv.Success) {
                info.Kind = DrawingRevisionKind.VersionReplace;
                info.Tag = "-" + mv.Groups["ver"].Value.ToUpperInvariant();
                info.Note = "变更核查 识别为版本替换图（" + info.Tag + "），请确认修订表已写清改前/改后具体内容（避免笼统写「调整尺寸」）";
                return info;
            }
            return info;
        }

        // 7. 螺纹规格解析 + 推荐最小退刀余量 + 盲螺纹孔工艺审计（《机加零件-定位销孔配合与公差速查.md》§3）
        public static bool ParseMetricThread(string threadSize, out double nomMm, out double pitchMm){
            nomMm = 0; pitchMm = 0;
            if (string.IsNullOrEmpty(threadSize)) return false;
            var m = ReMetricThread.Match(threadSize.Trim());
            if (!m.Success) return false;
            if (!double.TryParse(m.Groups["nom"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out nomMm) || nomMm <= 0) return false;
            if (m.Groups["pitch"].Success) {
                double.TryParse(m.Groups["pitch"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out pitchMm);
            }
            return true;
        }

        public static double RecommendedTapRunoutMm(string threadSize){
            double nom, pitch;
            if (!ParseMetricThread(threadSize, out nom, out pitch)) return 2.5;
            if (nom <= 3.1) return 1.5;
            if (nom <= 4.1) return 2.1;
            if (nom <= 5.1) return 2.4;
            if (nom <= 6.1) return 3.0;
            if (nom <= 8.1) return 3.8;
            if (nom <= 10.1) return 4.5;
            if (nom <= 12.1) return 5.25;
            return Math.Round(nom * 0.45, 1);
        }

        public static List<string> AuditTappedHoles(IList<ModelHole> holes, DrawingMaterialFamily mat, double[] partSizeM){
            var notes = new List<string>();
            if (holes == null || holes.Count == 0) return notes;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool anyTappedNonMetal = false;

            foreach (var h in holes) {
                if (h == null || h.Spec == null || h.Spec.Kind != HoleKind.Tapped || string.IsNullOrEmpty(h.Spec.ThreadSize)) continue;
                string ts = h.Spec.ThreadSize.Trim().ToUpperInvariant();
                double nom, pitch;
                if (!ParseMetricThread(ts, out nom, out pitch)) continue;
                if (h.Radius > 0 && !DrawingStyleRules.IsNominalTappedDiameter(h.Radius * 2000.0, ts)) continue;

                if (mat == DrawingMaterialFamily.NonMetal) anyTappedNonMetal = true;
                if (h.Through && !h.BlindLo && !h.BlindHi) continue;

                double holeDepthMm = DrawingStyleRules.NominalHoleDepthMm(h);
                if (holeDepthMm <= 0.1 && h.Hi > h.Lo) holeDepthMm = (h.Hi - h.Lo) * 1000.0;
                double threadDepthMm = h.Spec.ThreadFull ? holeDepthMm : (h.Spec.ThreadDepth > 0 ? h.Spec.ThreadDepth : h.Spec.EffectiveThreadDepth);
                if (threadDepthMm <= 0.1 || holeDepthMm <= 0.1) continue;

                // (a) 0 退刀余量或退刀余量严重不足（丝锥断底高危）
                double recRunout = RecommendedTapRunoutMm(ts);
                double actualRunout = holeDepthMm - threadDepthMm;
                if (h.Spec.ThreadFull || actualRunout < 0.5) {
                    string key = "runout0|" + ts + "|" + Math.Round(threadDepthMm, 1);
                    if (seen.Add(key)) {
                        notes.Add("工艺核查 盲螺纹孔 " + ts + " 有效深与底孔深相同（" + F1(threadDepthMm) + "mm，缺少 ≥" + F1(recRunout) + "mm 退刀余量易断丝锥），请核对底孔深");
                    }
                } else if (actualRunout < recRunout * 0.65) {
                    string key = "runoutLow|" + ts + "|" + Math.Round(threadDepthMm, 1) + "|" + Math.Round(holeDepthMm, 1);
                    if (seen.Add(key)) {
                        notes.Add("工艺核查 盲螺纹孔 " + ts + " 退刀余量仅 " + F1(actualRunout) + "mm（建议 ≥" + F1(recRunout) + "mm），请核对丝锥导锥余量");
                    }
                }

                // (b) 有效旋合深度与材料匹配（铝件 1.8d~2.0d，钢件 ≥1.2d）
                bool isAlu = mat == DrawingMaterialFamily.Aluminum || mat == DrawingMaterialFamily.AluminumProfile;
                bool isSteel = mat == DrawingMaterialFamily.CarbonSteel || mat == DrawingMaterialFamily.StainlessSteel
                    || mat == DrawingMaterialFamily.FreeCutStainless || mat == DrawingMaterialFamily.ToolSteel || mat == DrawingMaterialFamily.SpringSteel;
                if (isAlu && threadDepthMm < nom * 1.8 - 0.15) {
                    string key = "aluDepth|" + ts + "|" + Math.Round(threadDepthMm, 1);
                    if (seen.Add(key)) {
                        notes.Add("工艺核查 铝件盲螺纹孔 " + ts + " 有效深 " + F1(threadDepthMm) + "mm（<1.8d=" + F1(nom * 1.8) + "mm），铝件建议加深至 1.8d~2.0d 防滑牙");
                    }
                } else if (isSteel && threadDepthMm < nom * 1.2 - 0.15) {
                    string key = "steelDepth|" + ts + "|" + Math.Round(threadDepthMm, 1);
                    if (seen.Add(key)) {
                        notes.Add("工艺核查 盲螺纹孔 " + ts + " 有效深 " + F1(threadDepthMm) + "mm（<1.2d=" + F1(nom * 1.2) + "mm），请防过浅滑牙");
                    }
                }

                // (c) 盲孔孔底剩余壁厚检查（防止钻尖穿透或顶薄变形）
                if (partSizeM != null && partSizeM.Length >= 3) {
                    int ax = DominantAxisOf(h.Axis);
                    if (ax >= 0) {
                        double thickMm = partSizeM[ax] * 1000.0;
                        double remMm = thickMm - holeDepthMm;
                        double minWall = Math.Max(1.5, nom * 0.25);
                        if (remMm > 0.05 && remMm < minWall) {
                            string key = "wall|" + ts + "|" + Math.Round(holeDepthMm, 1);
                            if (seen.Add(key)) {
                                notes.Add("工艺核查 盲孔 " + ts + "（深 " + F1(holeDepthMm) + "mm）距背面剩壁仅 " + F1(remMm) + "mm，请核查是否顶穿或改为通孔");
                            }
                        }
                    }
                }
            }

            if (anyTappedNonMetal) {
                notes.Add("工艺核查 非金属件（POM/尼龙等）内螺纹建议镶钢丝螺套（牙套）防滑牙");
            }
            return notes;
        }

        // 8. 钣金工艺红线审计（《钣金件-折弯下料与DXF出图做法.md》）
        public static double MinSheetFlangeHeightMm(double thicknessMm){
            if (thicknessMm <= 1.05) return 6.0;
            if (thicknessMm <= 2.05) return 10.0;
            if (thicknessMm <= 3.05) return 13.5;
            if (thicknessMm <= 4.05) return 20.0;
            if (thicknessMm <= 5.05) return 22.0;
            if (thicknessMm <= 6.05) return 26.0;
            return Math.Ceiling(3.5 * thicknessMm);
        }

        public static List<string> AuditSheetMetal(ModelFacts facts, DrawingProcessCategory cat){
            var notes = new List<string>();
            if (facts == null) return notes;
            bool isSheet = facts.SheetMetal || cat == DrawingProcessCategory.SheetMetalThin
                || cat == DrawingProcessCategory.SheetMetalStandard || cat == DrawingProcessCategory.SheetMetalHeavy;
            if (!isSheet) return notes;

            double t = facts.SheetThicknessMm > 0.05
                ? facts.SheetThicknessMm
                : (facts.Size != null && facts.Size.Length >= 3 ? Math.Min(facts.Size[0], Math.Min(facts.Size[1], facts.Size[2])) * 1000.0 : 0);

            if (t >= 3.95 && facts.BendInnerRadiiMm != null && facts.BendInnerRadiiMm.Count > 0) {
                double minR = facts.BendInnerRadiiMm.Min();
                if (minR < t * 0.8 - 0.05) {
                    notes.Add("钣金红线 厚板 t=" + F1(t) + "mm 检测到过小折弯内圆角 R" + F1(minR)
                        + "（<0.8t），极易诱发外协擅自「刨槽折弯」导致承重骤降，建议放大内圆角至 ≥1.0t~1.5t 并明注「禁止刨槽折弯」");
                }
            }
            return notes;
        }

        // 9. 材料 × 热处理 × 表面处理 × 工艺一致性审计（《常用材料-选材热处理与表面处理速查.md》§1-§8）
        public static List<string> AuditMaterialAndSurface(DrawingProcessCategory cat, DrawingMaterialFamily mat, DrawingMeta meta, bool hasPrecisionFit, double maxSizeMm){
            var notes = new List<string>();
            string m = meta != null ? (meta.Material ?? "").Trim() : "";
            string pName = meta != null ? (meta.PartName ?? "").Trim() : "";
            string fStem = meta != null ? (meta.FileStem ?? "").Trim() : "";
            string surf = meta != null ? (meta.SurfaceTreatment ?? "").Trim() : "";
            string heat = meta != null ? (meta.HeatTreatment ?? "").Trim() : "";
            string allTreat = surf + " " + heat;

            if (fStem.Length > 0 && pName.Length == 0) {
                notes.Add("标题栏核查 模型未设置「零件名称」属性，标题栏名称格可能显示「错误: 没有参考」");
            }
            if (m.Length == 0 && cat != DrawingProcessCategory.Assembly && cat != DrawingProcessCategory.AluminumProfileFrame) {
                notes.Add("标题栏核查 模型未设置材料属性，请补充材料牌号");
            }

            // Cr12MoV 禁常规化学镀镍
            if (m.IndexOf("Cr12MoV", StringComparison.OrdinalIgnoreCase) >= 0
                && (allTreat.IndexOf("化学镍", StringComparison.Ordinal) >= 0 || allTreat.IndexOf("镀镍", StringComparison.Ordinal) >= 0)) {
                notes.Add("工艺红线 Cr12MoV 淬火态富铬氧化层易致化学镀镍起皮剥落，常规不镀化学镍（精磨涂防锈油或专项前处理）");
            }

            // 65Mn 严禁套用模具钢 HRC58-62
            if (mat == DrawingMaterialFamily.SpringSteel) {
                var mh = ReHrcNumber.Match(allTreat);
                if (mh.Success) {
                    double lo = 0, hi = 0;
                    double.TryParse(mh.Groups["lo"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lo);
                    if (mh.Groups["hi"].Success) double.TryParse(mh.Groups["hi"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out hi);
                    if (Math.Max(lo, hi) >= 54.0) {
                        notes.Add("工艺红线 65Mn 弹簧钢回火硬度应为 HRC42-48，严禁照搬模具钢 HRC55-62（极易脆断）");
                    }
                }
            }

            // SUS303 含硫易切削不锈钢严禁用于焊接件
            if (mat == DrawingMaterialFamily.FreeCutStainless && cat == DrawingProcessCategory.Weldment) {
                notes.Add("工艺红线 SUS303 含硫易切削不锈钢严禁用于焊接件（易热裂），请改用 SUS304");
            }

            // Q235 严禁写淬火
            if (m.IndexOf("Q235", StringComparison.OrdinalIgnoreCase) >= 0 && allTreat.IndexOf("淬火", StringComparison.Ordinal) >= 0) {
                notes.Add("工艺红线 Q235 低碳钢不可淬火，仅做焊后去应力退火");
            }

            // 45# / GCr15 / 7075 不宜作为主焊接件
            if (cat == DrawingProcessCategory.Weldment
                && (m.IndexOf("45#", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("GCr15", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("7075", StringComparison.OrdinalIgnoreCase) >= 0)) {
                notes.Add("工艺核查 " + m + " 焊接性差，不宜作为主焊接结构件（建议改用 Q235-B / Q355B）");
            }

            // 非金属表面处理应填「无」且不写热处理
            if (mat == DrawingMaterialFamily.NonMetal) {
                if ((surf.Length > 0 && surf != "无" && !surf.Equals("None", StringComparison.OrdinalIgnoreCase) && surf != "-" && surf != "/")
                    || heat.Length > 0 && heat != "无") {
                    notes.Add("工艺核查 非金属件表面处理应填「无」且不写热处理（当前：" + allTreat.Trim() + "）");
                }
            }

            // 铝型材出厂自带氧化，标题栏表面处理填「无」
            if ((cat == DrawingProcessCategory.AluminumProfileSingle || cat == DrawingProcessCategory.AluminumProfileFrame)
                && (surf.IndexOf("氧化", StringComparison.Ordinal) >= 0 || surf.IndexOf("灰白", StringComparison.Ordinal) >= 0)) {
                notes.Add("标题栏核查 铝型材自带阳极氧化，标题栏表面处理建议填「无」（当前：" + surf + "）");
            }

            // 耐磨铝需配硬质阳极氧化；普通铝合金「本色氧化」建议写全「本色光亮氧化」
            if (m.IndexOf("耐磨铝", StringComparison.Ordinal) >= 0 && surf.Length > 0 && surf.IndexOf("硬质", StringComparison.Ordinal) < 0) {
                notes.Add("工艺核查 耐磨铝建议配「硬质阳极氧化」（当前：" + surf + "），并注意膜厚对配合尺寸影响");
            } else if (mat == DrawingMaterialFamily.Aluminum && surf == "本色氧化") {
                notes.Add("工艺核查 铝合金需亮面效果请写全「本色光亮氧化」（简写「本色氧化」实作易发暗）");
            }

            // 5083 大底板建议注明去应力供货状态
            if (cat == DrawingProcessCategory.MachinedLargePlate && m.IndexOf("5083", StringComparison.OrdinalIgnoreCase) >= 0
                && m.IndexOf("去应力", StringComparison.Ordinal) < 0 && m.IndexOf("H111", StringComparison.OrdinalIgnoreCase) < 0) {
                notes.Add("工艺核查 5083 大底板建议明确去应力供货状态（如 5083-H111 / 去应力精铣铝板）以保平面度");
            }

            // 精密配合 × 镀层/电泳/硬质氧化终态验收核查
            if (hasPrecisionFit) {
                if (surf.IndexOf("电泳", StringComparison.Ordinal) >= 0) {
                    notes.Add("工艺红线 电泳漆膜较厚，不适用于带精密配合公差（H7/g6/k6）的表面");
                } else if (surf.IndexOf("化学镍", StringComparison.Ordinal) >= 0 || surf.IndexOf("镀硬铬", StringComparison.Ordinal) >= 0 || surf.IndexOf("硬质", StringComparison.Ordinal) >= 0) {
                    notes.Add("工艺核查 精密配合件带镀层/硬质氧化，请确认配合尺寸为镀/氧化后最终验收尺寸（外径+2×膜厚、内孔-2×膜厚）");
                }
            }

            // 铝型材 6m 定尺分片检查
            if ((cat == DrawingProcessCategory.AluminumProfileSingle || cat == DrawingProcessCategory.AluminumProfileFrame) && maxSizeMm > 6000.5) {
                notes.Add("型材红线 长度 " + Math.Round(maxSizeMm, 0).ToString("0", CultureInfo.InvariantCulture) + "mm 超出铝型材 6m（6000mm）定尺，请在立柱处分片");
            }

            return notes;
        }

        // 10. 按零件工艺大类生成无脏数据「技术要求」（《绘图规范.md》§6 + 《工程图-按零件类型出图要点.md》）
        public static List<string> BuildTechRequirements(DrawingProcessCategory cat, DrawingMaterialFamily mat, DrawingMeta meta,
            string sheetSize, double minThicknessMm, bool hasPrecisionFit, bool hasMachinedDatumOnWeld, DrawingRevisionInfo rev,
            bool hasEngraving = true){
            var lines = new List<string>();
            string surf = meta != null ? (meta.SurfaceTreatment ?? "").Trim() : "";
            string matStr = meta != null ? (meta.Material ?? "").Trim() : "";
            double defC = DefaultUndimensionedChamferMm(cat, sheetSize, minThicknessMm);
            string genTol = GeneralToleranceSpec(cat);

            switch (cat) {
                case DrawingProcessCategory.SheetMetalThin:
                    lines.Add("锐边倒钝、去毛刺。");
                    lines.Add("工件表面平整，不允许有划伤、磕碰、压痕等缺陷。");
                    lines.Add("未注折弯及外形尺寸公差按 " + genTol + " 执行。");
                    break;

                case DrawingProcessCategory.SheetMetalStandard:
                    lines.Add("锐边倒钝、去毛刺，折弯处不得有裂纹。");
                    lines.Add("工件表面不允许有划伤、磕碰、压痕等缺陷。");
                    lines.Add("未注折弯及外形尺寸公差按 " + genTol + " 执行。");
                    break;

                case DrawingProcessCategory.SheetMetalHeavy:
                    lines.Add("锐边倒钝、去毛刺，折弯处不得有裂纹。");
                    lines.Add("承重厚板折弯禁止刨槽折弯，须保证设计折弯内圆角。");
                    lines.Add("工件表面不允许有划伤、磕碰、压痕等缺陷。");
                    lines.Add("未注折弯及外形尺寸公差按 " + genTol + " 执行。");
                    break;

                case DrawingProcessCategory.Weldment:
                    lines.Add("气保焊（MAG 135），未注角焊缝焊脚按焊高对照表（以较薄件壁厚查表，K≤1.2t_min），图面单注优先；主承重焊缝连续满焊。");
                    lines.Add(hasMachinedDatumOnWeld
                        ? "焊后消除残余应力，校平矫直后再精加工图中基准面、安装面与精密孔。"
                        : "焊后消除残余应力并校平矫直，去除焊渣飞溅。");
                    lines.Add("焊缝外观均匀美观，无咬边、夹渣、气孔、裂纹、飞溅等缺陷。");
                    lines.Add("未注外形公差按 " + genTol + " 执行。");
                    if (surf.IndexOf("喷塑", StringComparison.Ordinal) >= 0 || surf.IndexOf("喷漆", StringComparison.Ordinal) >= 0) {
                        lines.Add("精加工面、精加孔及螺纹孔不允许喷漆/喷塑（须遮蔽），漆面无露底、针孔、划痕、积粉。");
                    }
                    break;

                case DrawingProcessCategory.AluminumProfileSingle:
                case DrawingProcessCategory.AluminumProfileFrame:
                    lines.Add("切割端面平整垂直，锐边去毛刺。");
                    lines.Add("型材表面保护完好，不允许有划伤、碰伤、夹持伤痕等缺陷。");
                    lines.Add("未注尺寸公差按 " + genTol + " 执行。");
                    break;

                case DrawingProcessCategory.NonMetal:
                    lines.Add("锐边倒钝、去毛刺，工件表面不允许有磕伤、划痕、崩边等缺陷。");
                    lines.Add("未注尺寸公差按 " + genTol + " 执行。");
                    lines.Add("表面处理：无（不做热处理）。");
                    break;

                case DrawingProcessCategory.Assembly:
                    lines.Add("装配前清除各零件毛刺、铁屑及油污，按图装配定位可靠。");
                    lines.Add("紧固件按规范力矩紧固，关键运动/振动部位涂防松胶并画防松线。");
                    lines.Add("装配后各运动机构动作顺畅无卡滞干涉，限位与防错复核合格。");
                    break;

                case DrawingProcessCategory.ShaftOrPin:
                    lines.Add("锐边倒钝，未注倒角 C" + (defC > 0 ? F1(defC) : "0.5") + "，去除毛刺。");
                    lines.Add("配合表面不允许有磕伤、碰伤、划痕及夹持伤痕。");
                    lines.Add("未注尺寸公差按 " + genTol + " 执行。");
                    if (hasPrecisionFit && (surf.IndexOf("化学镍", StringComparison.Ordinal) >= 0 || surf.IndexOf("镀硬铬", StringComparison.Ordinal) >= 0 || surf.IndexOf("硬质", StringComparison.Ordinal) >= 0)) {
                        lines.Add("图中配合尺寸为镀层/表面处理后最终验收尺寸。");
                    }
                    break;

                case DrawingProcessCategory.MachinedLargePlate:
                    lines.Add("锐边倒钝，未注倒角 C" + (defC > 0 ? F1(defC) : "1") + "，去除毛刺。");
                    lines.Add("工件表面不允许有磕伤、碰伤、夹持伤痕等缺陷。");
                    lines.Add("未注尺寸公差按 " + genTol + " 执行。");
                    if (matStr.IndexOf("5083", StringComparison.OrdinalIgnoreCase) >= 0) {
                        lines.Add("选用去应力供货状态精铣铝板，加工注意控制平面度。");
                    }
                    if (hasPrecisionFit && (surf.IndexOf("化学镍", StringComparison.Ordinal) >= 0 || surf.IndexOf("硬质", StringComparison.Ordinal) >= 0)) {
                        lines.Add("图中精密配合孔尺寸为镀层/氧化后最终验收尺寸。");
                    }
                    break;

                default: // MachinedSmall
                    lines.Add("锐边倒钝，未注倒角 C" + (defC > 0 ? F1(defC) : "0.5") + "，去除毛刺。");
                    lines.Add("工件表面不允许有磕伤、碰伤、夹持伤痕等缺陷。");
                    lines.Add("未注尺寸公差按 " + genTol + " 执行。");
                    if (hasPrecisionFit && (surf.IndexOf("化学镍", StringComparison.Ordinal) >= 0 || surf.IndexOf("镀硬铬", StringComparison.Ordinal) >= 0 || surf.IndexOf("硬质", StringComparison.Ordinal) >= 0)) {
                        lines.Add("图中精密配合尺寸为镀层/表面处理后最终验收尺寸。");
                    }
                    break;
            }

            if (hasEngraving && cat != DrawingProcessCategory.Assembly) {
                lines.Add("刻字字体要求：宋体五号字。");
            }

            if (rev != null && rev.Kind == DrawingRevisionKind.Rework) {
                lines.Add("原件追加工（" + rev.Tag + "）：仅按图面高亮/注明部位在原件上追加工，勿重新开料。");
            }

            var numbered = new List<string>(lines.Count);
            for (int i = 0; i < lines.Count; i++) numbered.Add((i + 1) + ". " + lines[i]);
            return numbered;
        }

        // 厚板折弯钣金件（t ≥ 4mm 且存在折弯特征，如 SK26.01-SD-15-019）需在图面空白区醒目标注带下划线的「禁止刨槽折弯」
        public static bool ShouldPlaceNoVGrooveBendNote(ModelFacts facts){
            if (facts == null || facts.ProcessCategory != DrawingProcessCategory.SheetMetalHeavy) return false;
            double t = facts.SheetThicknessMm;
            double minBoxMm = 0;
            if (facts.Size != null && facts.Size.Length >= 3) {
                minBoxMm = Math.Min(facts.Size[0], Math.Min(facts.Size[1], facts.Size[2])) * 1000.0;
                if (t <= 0.05) t = minBoxMm;
            }
            if (t < 3.95) return false;
            if (facts.BendInnerRadiiMm != null && facts.BendInnerRadiiMm.Count > 0) return true;
            return facts.SheetMetal && minBoxMm > t + Math.Max(0.8, t * 0.22);
        }

        public static string FormatTechRequirementsBlock(IList<string> numberedLines){
            if (numberedLines == null || numberedLines.Count == 0) return "";
            return "技术要求：\r\n" + string.Join("\r\n", numberedLines);
        }

        // 11. 图面交付第一层自动门禁（《AI出图与审图双层检查清单.md》§1 & 《AI画图常见错误与纠正方法.md》#7/#11）
        public static List<string> AuditSheetTexts(IEnumerable<string> texts, DrawingProcessCategory cat, DrawingMaterialFamily mat){
            var issues = new List<string>();
            if (texts == null) return issues;
            bool brokenRef = false, pathLeak = false, staleWeld = false, staleThinC1 = false, staleNetWord = false;
            foreach (var raw in texts) {
                if (string.IsNullOrEmpty(raw)) continue;
                string t = raw.Trim();
                if (t.Length == 0) continue;

                if (t.IndexOf("错误: 没有参考", StringComparison.Ordinal) >= 0
                    || t.IndexOf("错误：没有参考", StringComparison.Ordinal) >= 0
                    || t.IndexOf("Error: No reference", StringComparison.OrdinalIgnoreCase) >= 0) {
                    brokenRef = true;
                }
                if (ReLocalPathLeak.IsMatch(t)) {
                    pathLeak = true;
                }
                if (cat != DrawingProcessCategory.Weldment && cat != DrawingProcessCategory.Assembly) {
                    if (t.IndexOf("气保焊", StringComparison.Ordinal) >= 0
                        || t.IndexOf("焊高对照", StringComparison.Ordinal) >= 0
                        || t.IndexOf("焊脚高度", StringComparison.Ordinal) >= 0) {
                        staleWeld = true;
                    }
                }
                if (cat == DrawingProcessCategory.SheetMetalThin
                    || cat == DrawingProcessCategory.AluminumProfileSingle
                    || cat == DrawingProcessCategory.AluminumProfileFrame) {
                    if (t.IndexOf("未注倒角 C1", StringComparison.OrdinalIgnoreCase) >= 0
                        || t.IndexOf("未注倒角C1", StringComparison.OrdinalIgnoreCase) >= 0) {
                        staleThinC1 = true;
                    }
                }
                if (cat == DrawingProcessCategory.AluminumProfileFrame && t.IndexOf("网片", StringComparison.Ordinal) >= 0) {
                    staleNetWord = true;
                }
            }
            if (brokenRef) issues.Add("交付拦截 检测到标题栏/图面存在「错误: 没有参考」断链属性，请用属性卡补齐后重出");
            if (pathLeak) issues.Add("交付拦截 检测到图面含本机/服务器绝对路径字符串，请清理后再外发");
            if (staleWeld) issues.Add("模板脏数据 非焊接件图面残留焊接技术要求（气保焊/焊高），请检查模板");
            if (staleThinC1) issues.Add("模板脏数据 薄板(t≤2mm)/铝型材图面残留「未注倒角 C1」，已冲突规范");
            if (staleNetWord) issues.Add("模板脏数据 铝型材围栏图面含「网片」字样，建议统一改为「围栏段」");
            return issues;
        }

        // 12. 装配体（.asm）智能分流：识别天工「结构框架」铝型材架（如 SK26.01-SD-15-017/018/006）与方管焊接支架（如 009），
        // 避免误按 BOM 总装图跳过制造坐标、漏掉刻字或把地脚标准件混入框架总尺寸。
        public static bool IsAluminumProfileMemberName(string filePath, string compName){
            string s = ((filePath ?? "") + " " + (compName ?? "")).Trim();
            if (s.Length == 0) return false;
            if (ReSteelTubeMember.IsMatch(s) && s.IndexOf("铝", StringComparison.Ordinal) < 0) return false;
            return ReAluProfileMember.IsMatch(s);
        }

        public static bool IsSteelSectionMemberName(string filePath, string compName){
            string s = ((filePath ?? "") + " " + (compName ?? "")).Trim();
            if (s.Length == 0) return false;
            if (s.IndexOf("铝型材", StringComparison.Ordinal) >= 0 || s.IndexOf("6063", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (ReExplicitSteelSectionNoun.IsMatch(s)) return true;
            if (RePlateOrBlockNoun.IsMatch(s)) return false;
            if (!ReSteelTubeMember.IsMatch(s)) return false;
            var m3 = ReSection3D.Match(s);
            if (m3.Success) {
                double a, b, t;
                if (double.TryParse(m3.Groups["a"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out a)
                    && double.TryParse(m3.Groups["b"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out b)
                    && double.TryParse(m3.Groups["t"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out t)) {
                    double minSide = Math.Min(a, b);
                    if (t > 10.0 || minSide < 15.0 || t > minSide * 0.16) return false;
                }
            }
            return true;
        }

        public static bool IsWeldPlateOrBlockName(string filePath, string compName){
            string s = ((filePath ?? "") + " " + (compName ?? "")).Trim();
            return s.Length > 0 && RePlateOrBlockNoun.IsMatch(s);
        }

        public static bool IsProjectPartCode(string stem){
            string s = (stem ?? "").Trim();
            return s.Length > 0 && !ReStandardHardwareStem.IsMatch(s) && ReProjectPartCode.IsMatch(s);
        }

        public static bool IsTopAssemblyStem(string stem){
            string s = (stem ?? "").Trim();
            return s.Length > 0 && ReProjectPartCode.IsMatch(s) && ReTopAssemblyStem.IsMatch(s);
        }

        // 判断 childStem 是否为 parentStem 焊件/组件拆分出的内部下料子件（如 SK26.01-SD-15-009-1 / -02 / _1 / -底板）；
        // 注意：以 -00 / -000 结尾的顶层总装图号（如 SK26.01-SD-15-00）其下属 -01 是独立零件，不视为焊件内部子件。
        public static bool IsInternalSubPieceOfParent(string childStem, string parentStem){
            string cs = (childStem ?? "").Trim();
            string ps = (parentStem ?? "").Trim();
            if (cs.Length == 0 || ps.Length == 0) return false;
            if (string.Equals(cs, ps, StringComparison.OrdinalIgnoreCase)) return false;
            if (ReTopAssemblyStem.IsMatch(ps)) return false;
            if (!cs.StartsWith(ps + "-", StringComparison.OrdinalIgnoreCase)
                && !cs.StartsWith(ps + "_", StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            string tail = cs.Substring(ps.Length + 1).Trim();
            return tail.Length > 0 && ReInternalSubPieceSuffix.IsMatch(tail);
        }

        public static bool IsDistinctProjectManufacturedChild(string childStem, string rootStem){
            string cs = (childStem ?? "").Trim();
            if (cs.Length == 0) return false;
            string rs = (rootStem ?? "").Trim();
            if (rs.Length > 0) {
                if (string.Equals(cs, rs, StringComparison.OrdinalIgnoreCase)) return false;
                if (IsInternalSubPieceOfParent(cs, rs)) return false;
            }
            if (ReStandardHardwareStem.IsMatch(cs)) return false;
            if (IsAluminumProfileMemberName(cs, "") || IsSteelSectionMemberName(cs, "")) return false;
            return ReProjectPartCode.IsMatch(cs);
        }

        public static bool ShouldHideInProfileFrameView(string filePath, string compName){
            string fn = "";
            if (!string.IsNullOrEmpty(filePath)) {
                try { fn = System.IO.Path.GetFileName(filePath); } catch { fn = filePath; }
            }
            if (IsAluminumProfileMemberName(filePath, compName)) return false;
            if (fn.Length == 0 && string.IsNullOrEmpty(compName)) return false;
            return true;
        }

        public static string ExtractSectionSpecToken(string filePath, string compName, out bool isThreePart){
            isThreePart = false;
            string fn = "";
            if (!string.IsNullOrEmpty(filePath)) {
                try { fn = System.IO.Path.GetFileNameWithoutExtension(filePath); } catch { fn = filePath; }
            }
            string s = (fn + " " + (compName ?? "")).Trim();
            if (s.Length == 0) return "";
            var m3 = ReSection3D.Match(s);
            if (m3.Success) {
                isThreePart = true;
                return m3.Groups["a"].Value + "*" + m3.Groups["b"].Value + "*" + m3.Groups["t"].Value;
            }
            string full = (filePath ?? "") + " " + s;
            if (full.IndexOf("方管", StringComparison.Ordinal) >= 0 || full.IndexOf("方通", StringComparison.Ordinal) >= 0) {
                var msq = ReSquareTubeShort.Match(fn);
                if (msq.Success) {
                    isThreePart = true;
                    string a = msq.Groups["a"].Value;
                    return a + "*" + a + "*" + msq.Groups["t"].Value;
                }
            }
            var m2 = ReSection2D.Match(s);
            if (m2.Success) {
                return m2.Groups["a"].Value + "*" + m2.Groups["b"].Value;
            }
            var mc = ReSectionCompact.Match(s);
            if (mc.Success) {
                string ab = mc.Groups["ab"].Value;
                return ab.Substring(0, 2) + "*" + ab.Substring(2, 2);
            }
            return "";
        }

        // 将 .asm 工程图标题栏中的系统材料公式（如 %{材料|R1} / %{Material|R1} / %{pset=4pid=3|R1} / %{材料|G}）无损重绑为自定义属性动态公式（%{材料/CP|R1}），
        // 已重绑或不含该公式的字符串返回 null（幂等不重绑，保持与模型属性卡实时联动）。
        // 从文件名明确包含的中文后缀或纯中文名中提取零件名称兜底（如「SK26.01-W1197 传动轴01」→「传动轴01」、「按钮盒支架」→「按钮盒支架」）；
        // 纯代号文件名（如「SKSD-SP14-001」「SK26.01-SD-15-014」）绝不臆造名称，严格返回空串。
        static readonly Regex ReChineseChar = new Regex(@"[\u4e00-\u9fa5]");
        static readonly Regex ReCodePlusChineseName = new Regex(@"^[A-Za-z][A-Za-z0-9._\-]{2,}[\s_]+(?<name>[\u4e00-\u9fa5][^\r\n]*)$");

        public static string InferPartNameFromFileStem(string fileStem){
            string s = (fileStem ?? "").Trim();
            if (s.Length == 0 || !ReChineseChar.IsMatch(s)) return "";
            var m = ReCodePlusChineseName.Match(s);
            if (m.Success) return m.Groups["name"].Value.Trim();
            // 无前置英文图号段且首字符即中文（如「按钮盒支架」「L型钩子」除外：若首段不含连字符图号也允许）
            if (s.IndexOf('-') < 0) return s;
            return "";
        }

        public static string RebindAssemblyMaterialFormula(string raw){
            if (string.IsNullOrEmpty(raw)) return null;
            if (!ReAsmMaterialFormula.IsMatch(raw)) return null;
            string next = ReAsmMaterialFormula.Replace(raw, "%{材料/CP|${scope}}");
            return string.Equals(next, raw, StringComparison.Ordinal) ? null : next;
        }

        public static bool IsTrueBomOrMechanismStem(string stemOrTitle){
            string s = (stemOrTitle ?? "").Trim();
            if (s.Length == 0) return false;
            return IsTopAssemblyStem(s) || ReTrueBomAssemblyTitle.IsMatch(s) || ReMechanismAssemblyTitle.IsMatch(s);
        }

        static bool IsNonWeldableAssemblyMaterial(string mat){
            if (string.IsNullOrEmpty(mat)) return false;
            var fam = ClassifyMaterial(mat);
            return fam == DrawingMaterialFamily.Aluminum
                || fam == DrawingMaterialFamily.NonMetal
                || fam == DrawingMaterialFamily.CopperAlloy
                || fam == DrawingMaterialFamily.ToolSteel
                || fam == DrawingMaterialFamily.SpringSteel
                || fam == DrawingMaterialFamily.FreeCutStainless;
        }

        public static AssemblyDrawingRole ClassifyAssemblyRole(AssemblyFrameFacts af){
            if (af == null) return AssemblyDrawingRole.BomAssembly;
            string stem = (af.FileStem ?? "").Trim();
            string title = ((af.PartName ?? "") + " " + stem).Trim();
            string cat8 = (af.Category8 ?? "").Trim();
            string mat = (af.Material ?? "").Trim();
            string surf = (af.SurfaceTreatment ?? "").Trim();

            // 0. 明确命名为总装/整机/工位装配或 -00/-000 顶层装配图号 → 标准 BOM 装配图；运动机构/工位（如「焊接小车」「移载机构」「上料工位」）含独立子件 → 标准 BOM 装配图
            if (ReTrueBomAssemblyTitle.IsMatch(title) || IsTopAssemblyStem(stem)) {
                return AssemblyDrawingRole.BomAssembly;
            }
            if (ReMechanismAssemblyTitle.IsMatch(title) && (af.DistinctOtherProjectPartCount >= 1 || af.DistinctOtherProjectSubAsmCount >= 1)) {
                return AssemblyDrawingRole.BomAssembly;
            }

            bool hasChildWeldableSteel = af.AluProfileLeafCount == 0
                && af.ChildMaterials != null
                && af.ChildMaterials.Any(cm => !string.IsNullOrEmpty(cm) && ReWeldableStructuralSteel.IsMatch(cm));
            bool isNonWeldableMat = IsNonWeldableAssemblyMaterial(mat)
                || (mat.Length == 0 && !hasChildWeldableSteel && af.ChildMaterials != null && af.ChildMaterials.Count > 0
                    && af.ChildMaterials.All(cm => string.IsNullOrEmpty(cm) || IsNonWeldableAssemblyMaterial(cm)));
            bool hasPaintSurf = surf.IndexOf("喷塑", StringComparison.Ordinal) >= 0 || surf.IndexOf("喷漆", StringComparison.Ordinal) >= 0;
            bool hasWeldableSteelSignal = hasPaintSurf
                || ReExplicitWeldTitle.IsMatch(cat8)
                || hasChildWeldableSteel
                || (af.AluProfileLeafCount == 0 && (ReExplicitWeldTitle.IsMatch(title) || ReWeldableStructuralSteel.IsMatch(mat)));
            bool hasAnySteelSignal = af.SteelTubeLeafCount >= 1 || hasWeldableSteelSignal;

            // 1. 铝型材框架（含带 ≥2 个门/光栅/感应器支架/地脚等项目编号附件的型材架，出图时自动隐藏附件并标框架制造尺寸；排除挂有多套独立子装与大量机加件的完整工位）
            bool explicitAluFrame = (cat8.IndexOf("型材", StringComparison.Ordinal) >= 0
                || ReAluminumProfile.IsMatch(mat)
                || ReAluFrameTitle.IsMatch(title))
                && af.SteelTubeLeafCount == 0;
            if (explicitAluFrame && af.DistinctOtherProjectSubAsmCount <= 1
                && (af.AluProfileLeafCount >= 1 || af.StructuralFrameCount >= 1 || af.TotalLeafCount >= 2)) {
                return AssemblyDrawingRole.AluminumProfileFrame;
            }
            if (af.AluProfileLeafCount >= 2 && af.AluProfileLeafCount >= af.SteelTubeLeafCount) {
                int maxStructAcc = Math.Max(8, af.AluProfileLeafCount * 3);
                if (af.DistinctOtherProjectSubAsmCount == 0) {
                    if (af.DistinctOtherProjectPartCount < 2
                        || (af.StructuralFrameCount >= 1 && af.DistinctOtherProjectPartCount <= maxStructAcc)
                        || af.AluProfileLeafCount >= af.DistinctOtherProjectPartCount
                        || (ReFrameNounTitle.IsMatch(title) && af.AluProfileLeafCount * 2 >= af.DistinctOtherProjectPartCount)) {
                        return AssemblyDrawingRole.AluminumProfileFrame;
                    }
                } else if (af.DistinctOtherProjectSubAsmCount == 1
                    && af.StructuralFrameCount >= 1
                    && ReFrameNounTitle.IsMatch(title)
                    && af.DistinctOtherProjectPartCount <= Math.Max(6, af.AluProfileLeafCount * 2)) {
                    return AssemblyDrawingRole.AluminumProfileFrame;
                }
            }
            if (af.StructuralFrameCount >= 1 && !hasAnySteelSignal
                && af.DistinctOtherProjectSubAsmCount == 0
                && af.DistinctOtherProjectPartCount <= Math.Max(6, af.AluProfileLeafCount * 2 + 2)
                && (af.AluProfileLeafCount >= 1 || ReAluminumProfile.IsMatch(mat) || ReAluminumProfile.IsMatch(title) || ReFrameNounTitle.IsMatch(title))) {
                return AssemblyDrawingRole.AluminumProfileFrame;
            }

            // 2. 方管/型钢焊接框架及无方管多板拼焊件（不含外部独立运动机构子装配，且排除带紧固件/铝件/45#的螺接工装组件）
            if (af.DistinctOtherProjectSubAsmCount == 0) {
                bool explicitWeld = cat8.IndexOf("焊", StringComparison.Ordinal) >= 0 || ReExplicitWeldTitle.IsMatch(title);
                if (explicitWeld && (af.TotalLeafCount >= 2 || af.StructuralFrameCount >= 1)) {
                    return AssemblyDrawingRole.WeldmentFrame;
                }
                if (af.AluProfileLeafCount == 0 && af.DistinctOtherProjectPartCount == 0
                    && af.StandardOrVendorLeafCount == 0 && !isNonWeldableMat
                    && af.ParentSubPieceLeafCount >= 2 && af.TotalLeafCount >= 2) {
                    return AssemblyDrawingRole.WeldmentFrame;
                }
                if (af.SteelTubeLeafCount >= 1 || (af.StructuralFrameCount >= 1 && hasWeldableSteelSignal)) {
                    int weldMembers = af.SteelTubeLeafCount + af.WeldPlateOrBlockLeafCount + af.InternalSubPieceLeafCount;
                    if (af.DistinctOtherProjectPartCount < 2
                        || (af.StructuralFrameCount >= 1 && af.DistinctOtherProjectPartCount <= Math.Max(6, weldMembers * 2))
                        || weldMembers >= af.DistinctOtherProjectPartCount
                        || ((hasPaintSurf || ReWeldableStructuralSteel.IsMatch(mat)) && Math.Max(1, weldMembers) * 2 >= af.DistinctOtherProjectPartCount)) {
                        return AssemblyDrawingRole.WeldmentFrame;
                    }
                }
                if (af.AluProfileLeafCount == 0 && af.DistinctOtherProjectPartCount == 0
                    && af.StandardOrVendorLeafCount == 0 && !isNonWeldableMat
                    && af.TotalLeafCount >= 2 && hasWeldableSteelSignal
                    && (af.WeldPlateOrBlockLeafCount >= 2 || af.InternalSubPieceLeafCount >= 2)) {
                    return AssemblyDrawingRole.WeldmentFrame;
                }
            }

            return AssemblyDrawingRole.BomAssembly;
        }

        // 推断焊接件默认标题栏材质（优先沿用焊件自身属性或子件主导钢材牌号，如 Q235-B / SUS304，缺省方管/碳钢焊件按规范填 Q235-B）
        public static string InferWeldmentMaterial(AssemblyFrameFacts af){
            if (af == null) return "Q235-B";
            string own = (af.Material ?? "").Trim();
            if (own.Length > 0) return own;
            if (af.ChildMaterials != null && af.ChildMaterials.Count > 0) {
                var top = TopDistinctTokens(af.ChildMaterials, 1);
                if (top.Count > 0) {
                    string cm = top[0];
                    if (string.Equals(cm, "Q235", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cm, "Q235B", StringComparison.OrdinalIgnoreCase)) {
                        return "Q235-B";
                    }
                    return cm;
                }
            }
            return "Q235-B";
        }

        public static string InferFrameMaterialSpecNote(AssemblyFrameFacts af, DrawingProcessCategory cat){
            if (af == null) return "";
            if (cat == DrawingProcessCategory.AluminumProfileFrame) {
                var top = TopDistinctTokens(af.AluSectionTokens, 2);
                if (top.Count > 0) return "使用" + string.Join("、", top.ToArray()) + "铝型材";
                return "";
            }
            if (cat == DrawingProcessCategory.Weldment) {
                var top = TopDistinctTokens(af.SteelSectionTokens, 1);
                if (top.Count > 0) {
                    string tok = top[0];
                    string[] ps = tok.Split('*');
                    bool isRect = ps.Length >= 2 && !string.Equals(ps[0], ps[1], StringComparison.Ordinal);
                    return "使用" + tok + (isRect ? "矩管焊接" : "方管焊接");
                }
            }
            return "";
        }

        public static double InferProfileSectionMm(AssemblyFrameFacts af){
            if (af == null) return 40.0;
            var src = af.AluSectionTokens.Count > 0 ? af.AluSectionTokens : af.SteelSectionTokens;
            var top = TopDistinctTokens(src, 1);
            if (top.Count > 0) {
                string[] ps = top[0].Split('*');
                double v;
                if (ps.Length >= 1 && double.TryParse(ps[0], NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 15.0 && v <= 200.0) {
                    return v;
                }
            }
            return 40.0;
        }

        static List<string> TopDistinctTokens(IList<string> tokens, int maxCount){
            var res = new List<string>();
            if (tokens == null || tokens.Count == 0) return res;
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var firstSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int order = 0;
            foreach (var raw in tokens) {
                string k = (raw ?? "").Trim();
                if (k.Length == 0) continue;
                int c;
                if (counts.TryGetValue(k, out c)) {
                    counts[k] = c + 1;
                } else {
                    counts[k] = 1;
                    firstSeen[k] = order++;
                }
            }
            foreach (var kv in counts.OrderByDescending(x => x.Value).ThenBy(x => firstSeen[x.Key])) {
                res.Add(kv.Key);
                if (res.Count >= maxCount) break;
            }
            return res;
        }

        // 13. 引线注释（刻字 / Note 气泡）钝角几何校验：
        // 设箭头尖为 (arrowX, arrowY)，引线折点为 (elbowX, elbowY)，水平文字自折点向西 (-X) 或向东 (+X) 延伸，
        // 则引线向量 L = (arrowX - elbowX, arrowY - elbowY) 与文字方向向量 T = (±1, 0) 夹角余弦 cosθ = (L·T)/|L|。
        // 文字落在钝角内当且仅当 cosθ <= -0.34（θ ≥ 110°）且存在明显斜向折角 |ly|/len ≥ 0.16（θ < 171°，排除 180° 平直无折点共线），杜绝文字钻入引线下方锐角。
        public static bool IsBalloonAngleObtuse(double arrowX, double arrowY, double elbowX, double elbowY, bool textExtendsWest, out double cosTheta){
            cosTheta = 1.0;
            double lx = arrowX - elbowX;
            double ly = arrowY - elbowY;
            double len = Math.Sqrt(lx * lx + ly * ly);
            if (len < 1e-6) return false;
            double tx = textExtendsWest ? -1.0 : 1.0;
            cosTheta = (lx * tx) / len;
            return cosTheta <= -0.34 && (Math.Abs(ly) / len) >= 0.16;
        }

        public static bool ChooseObtuseTextWestSide(double arrowX, double elbowX){
            return elbowX < arrowX;
        }

        // 计算引线气泡在天工 AddVertex(xLeft, y, 0) 语义下的精确钝角折点与左边界坐标（兼顾 forceWest==null 自动选边、西侧 actualW 左移校准及图框边界防溢出翻转）
        public static void PlanObtuseBalloonPlacement(double arrowX, double arrowY, double reqElbowX, double reqElbowY,
            double actualTextW, double sheetW, bool? forceWest, double? desiredWestElbowX,
            out bool goWest, out double targetElbowX, out double addVertexLeftX){
            double sw = sheetW > 0.05 ? sheetW : 0.420;
            double tw = Math.Max(0.004, Math.Min(0.200, actualTextW));
            double dy = Math.Abs(arrowY - reqElbowY);
            double minPull = Math.Max(0.008, dy * 0.45);

            bool wantWest = forceWest.HasValue ? forceWest.Value : ChooseObtuseTextWestSide(arrowX, reqElbowX);
            double rawWestElbow = desiredWestElbowX.HasValue ? desiredWestElbowX.Value : reqElbowX;
            double westElbow = Math.Min(rawWestElbow, arrowX - minPull);
            if (westElbow - tw < 0.005 && (arrowX - minPull) - tw >= 0.005) {
                westElbow = arrowX - minPull;
            }
            double westLeft = westElbow - tw;

            double eastElbow = Math.Max(reqElbowX, arrowX + minPull);
            if (eastElbow + tw > sw - 0.005 && (arrowX + minPull) + tw <= sw - 0.005) {
                eastElbow = arrowX + minPull;
            }

            if (!forceWest.HasValue) {
                if (wantWest && westLeft < 0.0045 && (eastElbow + tw <= sw - 0.0045)) {
                    wantWest = false;
                } else if (!wantWest && (eastElbow + tw > sw - 0.0045) && westLeft >= 0.0045) {
                    wantWest = true;
                }
            }

            if (wantWest) {
                goWest = true;
                targetElbowX = westElbow;
                addVertexLeftX = Math.Max(0.004, westLeft);
            } else {
                goWest = false;
                targetElbowX = eastElbow;
                addVertexLeftX = eastElbow;
            }
        }

        static int DominantAxisOf(V3 v){
            double ax = Math.Abs(v.X), ay = Math.Abs(v.Y), az = Math.Abs(v.Z);
            if (ax >= 0.999) return 0;
            if (ay >= 0.999) return 1;
            if (az >= 0.999) return 2;
            return -1;
        }

        static string F1(double v){
            return Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
