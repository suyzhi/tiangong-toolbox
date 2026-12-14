using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TianGongCadSuite {
    public sealed class DrawingOutcome {
        public string Model, Output, Sheet = "", Scale = "", Style = "";
        public bool Ok;
        public int Views, Dimensions, Failed, Holes, HoleCallouts, Radii;
        public int Required, Covered;            // 完成度：要标的落点 / 标上的（见 DrawingCoverage）
        public readonly List<string> Notes = new List<string>();
        public double Completeness { get { return Required == 0 ? 1 : (double)Covered / Required; } }
    }

    // 一键出图的批量清单（纯逻辑）：装配里哪些零件要出图。
    // 普查：出了图的都是公司编号的加工件（SK26.01-OK310-02-004、YF25.07G01-L1-M30-02-015），
    // 外购件 / 标准件（MISUMI-、OMRON-、GB╱T 6177.1、B6901ZZ 轴承……）没有图。默认只勾加工件，用户可以自己改勾。
    public sealed class DrawingJob {
        public string File = "";
        public string Kind = "";        // 装配 / 零件 / 钣金
        public int Count;               // 装配里用了几个
        public bool Selected;
        public bool ExplicitSelected;   // 用户通过「添加文件…」显式指定勾选，后续追加文件夹时不覆盖
        public bool HasDrawing;         // 旁边已经有同名 .dft
        public string Reason = "";      // 没勾上的原因（外购件 / 标准件）
        public string Status = "";
        public DrawingOutcome Result;
        public string Name { get { return Path.GetFileNameWithoutExtension(File); } }
    }

    public static class DrawingBatch {
        // GB 后若紧跟「两位数字.两位数字」（如 GB26.01 项目编号）不视为国标标准件前缀；SKSD- 为公司标准件编码
        static readonly Regex Vendor = new Regex(@"^(SKSD-|MISUMI|OMRON|SMC|CKD|FESTO|AIRTAC|THK|HIWIN|NSK|SKF|KEYENCE|SICK|IGUS|MV-|MVL-|PISCO|KOGANEI|NBK|GB╱T|GB/T|GB(?!\d{2}\.\d{2})|ISO|DIN|JIS|ANSI)", RegexOptions.IgnoreCase);
        static readonly Regex StdWords = new Regex("螺钉|螺栓|螺母|垫圈|弹簧垫片|平垫片|止动垫片|齿形垫片|弹垫|平垫|销钉|圆柱销|轴承|弹簧|卡簧|挡圈|铆钉|拉铆|铰链|把手|脚杯|万向轮|气缸|电机|传感器|接头|堵头|导轨|滑块|丝杆|联轴器|Bearing|Screw|Bolt|Nut|Washer", RegexOptions.IgnoreCase);
        static readonly Regex RawProfileStock = new Regex(@"型材", RegexOptions.IgnoreCase);
        static readonly Regex ManufacturedFrameHint = new Regex(@"架|框|栏|座|组件|焊", RegexOptions.IgnoreCase);
        static readonly Regex Bearing = new Regex(@"^\d{3,5}(ZZ|2RS|RS)?$", RegexOptions.IgnoreCase);
        static readonly Regex ReInternalFrameContainer = new Regex(@"^(?:框架|结构框架|焊件|Frame|StructuralFrame|Weldment)(?:[\s_-]*\d+)?$", RegexOptions.IgnoreCase);
        static readonly Regex ReFrameAutoGussetOrCap = new Regex(@"^(?:角撑板|端盖|封口板|Gusset|EndCap)(?:[\s_-]*\d+)?$", RegexOptions.IgnoreCase);
        static readonly Regex ReNumberedRawWeldMember = new Regex(@"^(?:底板|顶板|安装板|筋板|肋板|封板|端板|立板|侧板|盖板|连接板|耳板|方管|矩管|圆管|槽钢|角钢|立柱|横梁|斜撑)[\s_-]*\d+$", RegexOptions.IgnoreCase);

        // 项目前缀：「SK26.01-OK310-02-01A」→「SK26.01」；没有就空
        public static string Project(string name){
            var m = Regex.Match(name ?? "", @"^([A-Za-z]{1,6}\d{2}\.\d{2}[A-Za-z0-9]*)");
            return m.Success ? m.Groups[1].Value : "";
        }

        // 判断是否为天工「结构框架」自动生成的内部子装配（如 框架_1.asm）或 Frames\ 下料构件文件
        public static bool IsStructuralFrameInternalFile(string file){
            if (string.IsNullOrEmpty(file)) return false;
            string name = Path.GetFileNameWithoutExtension(file) ?? "";
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            if (ext == ".asm" && ReInternalFrameContainer.IsMatch(name.Trim())) return true;
            if (Project(name).Length > 0 || DrawingStandardsRules.IsProjectPartCode(name)) return false;
            string norm = file.Replace('/', '\\');
            return norm.IndexOf("\\Frames\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 判断是否为无项目图号的原始型材/方管条料或结构框架自动生成的角撑板/端盖/编号板材子件
        public static bool IsRawMemberOrGussetFile(string file, bool hasAsmContext = true){
            if (string.IsNullOrEmpty(file)) return false;
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            if (ext == ".asm") return false;
            string name = (Path.GetFileNameWithoutExtension(file) ?? "").Trim();
            if (name.Length == 0) return false;
            if (Project(name).Length > 0 || DrawingStandardsRules.IsProjectPartCode(name)) return false;
            if (ReFrameAutoGussetOrCap.IsMatch(name)) return true;
            if (hasAsmContext && ReNumberedRawWeldMember.IsMatch(name)) return true;
            if (DrawingStandardsRules.IsAluminumProfileMemberName(file, "")
                || DrawingStandardsRules.IsSteelSectionMemberName(file, "")) {
                return true;
            }
            return false;
        }

        public static bool IsPotentialFabricationAsmStem(string asmStem){
            string s = (asmStem ?? "").Trim();
            if (s.Length == 0) return false;
            return !DrawingStandardsRules.IsTrueBomOrMechanismStem(s);
        }

        public static bool IsStandardOrVendorName(string filePath, string compName = ""){
            string fp = filePath ?? "";
            if (fp.IndexOf("Standard Parts", StringComparison.OrdinalIgnoreCase) >= 0
                || fp.IndexOf("标准件", StringComparison.OrdinalIgnoreCase) >= 0) {
                return true;
            }
            string stem = "";
            if (fp.Length > 0) {
                try { stem = Path.GetFileNameWithoutExtension(fp) ?? ""; } catch { stem = fp; }
            }
            string probe = stem.Length > 0 ? stem : (compName ?? "").Trim();
            if (probe.Length == 0) return false;
            if (Vendor.IsMatch(probe)) return true;
            if (Bearing.IsMatch(probe) || Regex.IsMatch(probe, @"^B?\d{4,5}ZZ", RegexOptions.IgnoreCase)) return true;
            if (Project(probe).Length > 0 || DrawingStandardsRules.IsProjectPartCode(probe)) return false;
            return StdWords.IsMatch(probe);
        }

        static bool DirectoryHasNonInternalAsm(string dir){
            if (string.IsNullOrEmpty(dir)) return false;
            try {
                if (Directory.Exists(dir)) {
                    foreach (string asmFile in Directory.GetFiles(dir, "*.asm")) {
                        if (!IsStructuralFrameInternalFile(asmFile)
                            && IsPotentialFabricationAsmStem(Path.GetFileNameWithoutExtension(asmFile))) {
                            return true;
                        }
                    }
                }
            } catch { }
            return false;
        }

        // 从一批文件路径中推断主导项目前缀（解决扫描文件夹或总装未带项目前缀时 topProject 为空导致杂件混入勾选）
        public static string InferDominantProject(IEnumerable<string> files){
            if (files == null) return "";
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string best = "";
            int bestCount = 0;
            foreach (var f in files) {
                if (string.IsNullOrEmpty(f)) continue;
                string p = Project(Path.GetFileNameWithoutExtension(f));
                if (p.Length == 0) continue;
                int c;
                counts.TryGetValue(p, out c);
                c++;
                counts[p] = c;
                if (c > bestCount) {
                    bestCount = c;
                    best = p;
                }
            }
            return best;
        }

        public static string TryFindParentAssemblyStem(string file, IEnumerable<string> batchAsmStems = null){
            if (string.IsNullOrEmpty(file)) return "";
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            if (ext == ".asm") return "";
            string stem = (Path.GetFileNameWithoutExtension(file) ?? "").Trim();
            if (stem.Length == 0) return "";
            if (batchAsmStems != null) {
                foreach (var aStem in batchAsmStems) {
                    if (DrawingStandardsRules.IsInternalSubPieceOfParent(stem, aStem)) return aStem;
                }
            }
            try {
                string dir = Path.GetDirectoryName(file) ?? "";
                if (dir.Length > 0 && Directory.Exists(dir)) {
                    foreach (string asmFile in Directory.GetFiles(dir, "*.asm")) {
                        string aStem = Path.GetFileNameWithoutExtension(asmFile) ?? "";
                        if (DrawingStandardsRules.IsInternalSubPieceOfParent(stem, aStem)) return aStem;
                    }
                }
            } catch { }
            return "";
        }

        // 这个文件默认要不要出图；不要时给原因
        public static bool Custom(string file, string topProject, out string reason){
            return Custom(file, topProject, out reason, null);
        }

        public static bool Custom(string file, string topProject, out string reason, IEnumerable<string> batchAsmStems){
            reason = "";
            string name = Path.GetFileNameWithoutExtension(file ?? "");
            string dir = Path.GetDirectoryName(file ?? "") ?? "";
            if (IsStructuralFrameInternalFile(file)) {
                reason = (file ?? "").EndsWith(".asm", StringComparison.OrdinalIgnoreCase) ? "结构框架内部子装配" : "结构框架内部型材/管材构件";
                return false;
            }
            if (dir.IndexOf("Standard Parts", StringComparison.OrdinalIgnoreCase) >= 0 || dir.IndexOf("标准件", StringComparison.Ordinal) >= 0) { reason = "标准件库里的零件"; return false; }
            if (Vendor.IsMatch(name)) { reason = "外购件 / 标准件（看名字）"; return false; }
            if (Bearing.IsMatch(name) || Regex.IsMatch(name, @"^B?\d{4,5}ZZ", RegexOptions.IgnoreCase)) { reason = "轴承"; return false; }
            string parentAsm = TryFindParentAssemblyStem(file, batchAsmStems);
            if (parentAsm.Length > 0) {
                reason = "属于焊件/组件「" + parentAsm + "」内部子件";
                return false;
            }
            // 先查公司项目图号再匹配通用外购词：避免「SK26.01-OK310-02-015-气缸安装板 / 电机座 / 轴承座 / 传感器支架」等自制加工件被误杀
            string p = Project(name);
            if (p.Length > 0) {
                if (!string.IsNullOrEmpty(topProject) && !string.Equals(p, topProject, StringComparison.OrdinalIgnoreCase)) { reason = "别的项目的零件（" + p + "）"; return false; }
                return true;
            }
            if (StdWords.IsMatch(name)) { reason = "外购件 / 标准件（看名字）"; return false; }
            if (RawProfileStock.IsMatch(name) && !ManufacturedFrameHint.IsMatch(name)) { reason = "外购型材条料（看名字）"; return false; }
            bool hasAsmCtx = (batchAsmStems != null && batchAsmStems.Any(IsPotentialFabricationAsmStem)) || DirectoryHasNonInternalAsm(dir);
            if (IsRawMemberOrGussetFile(file, hasAsmCtx)) { reason = "型材/管材条料或框架内部筋板"; return false; }
            if (!string.IsNullOrEmpty(topProject)) { reason = "不是公司编号（多半是外购件）"; return false; }
            return true;
        }

        // 结合整批文件上下文（同批出现的 .asm 焊件主图号 + 自动推断主导项目前缀）二次校准默认勾选，
        // 自动取消勾选 <ParentStem>-1 等焊件拆分下料子件及无图号原始管板构件。
        public static void ApplyBatchContext(IList<DrawingJob> jobs, string explicitTopProject = "", int keepSelectedHeadCount = 0){
            if (jobs == null || jobs.Count == 0) return;
            var asmStems = new List<string>();
            var allFiles = new List<string>(jobs.Count);
            for (int i = 0; i < jobs.Count; i++) {
                var j = jobs[i];
                if (j == null || string.IsNullOrEmpty(j.File)) continue;
                allFiles.Add(j.File);
                if (j.File.EndsWith(".asm", StringComparison.OrdinalIgnoreCase) && !IsStructuralFrameInternalFile(j.File)) {
                    string s = Path.GetFileNameWithoutExtension(j.File) ?? "";
                    if (s.Length > 0) asmStems.Add(s);
                }
            }
            string effProj = !string.IsNullOrEmpty(explicitTopProject) ? explicitTopProject : InferDominantProject(allFiles);
            for (int i = keepSelectedHeadCount; i < jobs.Count; i++) {
                var j = jobs[i];
                if (j == null || j.ExplicitSelected || string.IsNullOrEmpty(j.File)) continue;
                string why;
                bool ok = Custom(j.File, effProj, out why, asmStems);
                j.Selected = ok;
                j.Reason = ok ? "" : why;
            }
        }

        public static string KindOf(string file){
            string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
            return ext == ".asm" ? "装配" : ext == ".psm" ? "钣金" : "零件";
        }

        // 查找模型旁边已有的工程图：依次匹配「名字.dft」「名字(自动).dft」「名字(自动N).dft」，保证状态列与双击打开一致
        public static string FindDrawing(string file){
            if (string.IsNullOrEmpty(file)) return "";
            try {
                string dir = Path.GetDirectoryName(file) ?? "";
                string stem = Path.GetFileNameWithoutExtension(file) ?? "";
                if (dir.Length == 0 || stem.Length == 0) return "";
                string direct = Path.Combine(dir, stem + ".dft");
                if (File.Exists(direct)) return direct;
                string auto = Path.Combine(dir, stem + "(自动).dft");
                if (File.Exists(auto)) return auto;
                for (int k = 2; k <= 20; k++) {
                    string alt = Path.Combine(dir, stem + "(自动" + k + ").dft");
                    if (File.Exists(alt)) return alt;
                }
            } catch { }
            return "";
        }

        // 已有的图：同名 .dft 或 (自动).dft 在模型旁边
        public static bool HasDrawing(string file){
            return FindDrawing(file).Length > 0;
        }

        // 按目录一次枚举 .dft 缓存检查（供载入装配 / 添加文件 / 刷新状态共用，避免加密盘上逐文件 File.Exists 慢 I/O）
        public static bool HasDrawingCached(string file, Dictionary<string, HashSet<string>> dirCache){
            if (string.IsNullOrEmpty(file)) return false;
            try {
                string dir = Path.GetDirectoryName(file) ?? "";
                string stem = Path.GetFileNameWithoutExtension(file) ?? "";
                if (dir.Length == 0 || stem.Length == 0) return false;
                HashSet<string> dfts;
                if (!dirCache.TryGetValue(dir, out dfts)) {
                    dfts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try {
                        if (Directory.Exists(dir))
                            foreach (string f in Directory.GetFiles(dir, "*.dft")) dfts.Add(Path.GetFileName(f));
                    } catch { }
                    dirCache[dir] = dfts;
                }
                if (dfts.Contains(stem + ".dft") || dfts.Contains(stem + "(自动).dft")) return true;
                string autoPrefix = stem + "(自动";
                foreach (string name in dfts) {
                    if (name.Length > autoPrefix.Length + 5
                        && name.StartsWith(autoPrefix, StringComparison.OrdinalIgnoreCase)
                        && name.EndsWith(").dft", StringComparison.OrdinalIgnoreCase)) {
                        string num = name.Substring(autoPrefix.Length, name.Length - autoPrefix.Length - 5);
                        int k;
                        if (num.Length > 0 && int.TryParse(num, out k) && k >= 2) return true;
                    }
                }
            } catch { }
            return false;
        }
    }
}
