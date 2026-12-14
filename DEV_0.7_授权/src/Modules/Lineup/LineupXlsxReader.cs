using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace TianGongCadSuite {
    internal sealed class LineupCellMerge {
        public int R1, C1, R2, C2;
    }

    // Lineup Excel 工作簿读取器：
    // · 明文 .xlsx / .xlsm：走零依赖纯 OpenXML 快速通道；
    // · 公司透明加密（%TSD-Header%）与旧版 .xls（OLE2）：自动改走本机 Excel / WPS 官方 COM 接口只读读取，
    //   在内存中直接提取单元格，不落盘任何明文副本；
    // · 两条通道共享同一套 BOM 解析、纵向合并单元格展开与 LineUP第三版_CAD 抬头提取逻辑。
    public static class LineupXlsxReader {
        const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        internal const int MaxBomCols = 30;

        static readonly HashSet<string> PlaceholderNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "/", "\\", "-", "--", "---", "—", "——", "无", "空", "略", "N/A", "NA", "NONE",
            "待定", "待填", "待编号", "预留", "空位", "空位预留", "备用", "同上", "0"
        };

        internal static bool IsPlaceholderNumber(string raw) {
            if (string.IsNullOrWhiteSpace(raw)) return true;
            string s = raw.Trim();
            if (PlaceholderNumbers.Contains(s)) return true;
            if (s.All(c => c == '-' || c == '/' || c == '_' || c == '—' || c == '\\')) return true;
            return false;
        }

        static string CleanBomCell(string raw, bool collapseSingleLine) {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Replace("\r\n", "\n").Trim();
            if (collapseSingleLine) {
                s = Regex.Replace(s, @"\s+", " ").Trim();
            }
            return s;
        }

        static bool IsRepeatedHeaderRow(string[] vals) {
            if (vals == null || vals.Length < 11) return false;
            int headerHits = 0;
            int nonEmpty = 0;
            for (int i = 0; i < vals.Length; i++) {
                if (string.IsNullOrWhiteSpace(vals[i])) continue;
                nonEmpty++;
                if (LineupTableData.MatchBomHeaderField(vals[i]) >= 0) headerHits++;
            }
            return nonEmpty >= 2 && headerHits >= 2 && headerHits == nonEmpty;
        }

        static readonly string[] SectionPrefixes = {
            "CYLINDER LIST",
            "PNEUMATIC SOLENOID/VALVE LIST",
            "CYLINDER POSITION SENSOR LIST",
            "GENERAL CHECK SENSOR LIST",
            "OTHER ELECTRICAL PARTS LIST"
        };

        static readonly string[][] ChineseSectionKeywords = {
            new[] { "气缸列表", "气缸清单" },
            new[] { "气动线圈", "阀片列表", "阀片清单", "电磁阀列表", "电磁阀清单", "阀列表", "阀清单" },
            new[] { "气缸位置传感器", "气缸传感器列表", "气缸传感器清单", "磁性开关列表", "磁性开关清单" },
            new[] { "普通检测类传感器", "普通传感器列表", "普通传感器清单", "检测传感器列表", "检测传感器清单", "传感器列表", "传感器清单" },
            new[] { "其他电气器件", "其他电气件列表", "其他电气件清单", "电气元件列表", "电气元件清单" }
        };

        static readonly string[][] ChineseSectionExact = {
            new[] { "气缸" },
            new[] { "阀片", "电磁阀" },
            new[] { "气缸传感器", "磁性开关" },
            new[] { "普通传感器", "传感器" },
            new[] { "其他电气件", "其他电气" }
        };

        static readonly Regex SkNumberLooksLikeCode = new Regex(@"^[A-Z0-9]{1,8}[-_][A-Z0-9]|^(SE|E)\d+", RegexOptions.IgnoreCase);
        static readonly Regex CylSensorNumRx = new Regex(@"Y\d+C\d+(?:-\d+)?[-_]?[HWM]\d*$", RegexOptions.IgnoreCase);
        static readonly Regex CylNumRx = new Regex(@"Y\d+C\d+", RegexOptions.IgnoreCase);
        static readonly Regex ValveNumRx = new Regex(@"Y\d+V\d+", RegexOptions.IgnoreCase);
        static readonly Regex GeneralSensorNumRx = new Regex(@"(?:^|-)SE\d+", RegexOptions.IgnoreCase);
        static readonly Regex OtherElecNumRx = new Regex(@"(?:^|-)E\d+", RegexOptions.IgnoreCase);

        internal static int MatchSectionIndex(string text) {
            if (string.IsNullOrWhiteSpace(text)) return -1;
            string s = text.Trim();
            int idx = Array.FindIndex(SectionPrefixes, p => s.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) return idx;
            if (SkNumberLooksLikeCode.IsMatch(s)) return -1;
            for (int i = 0; i < ChineseSectionExact.Length; i++) {
                foreach (var ex in ChineseSectionExact[i]) {
                    if (string.Equals(s, ex, StringComparison.OrdinalIgnoreCase)) return i;
                }
            }
            for (int i = 0; i < ChineseSectionKeywords.Length; i++) {
                foreach (var kw in ChineseSectionKeywords[i]) {
                    if (s.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 && s.Length <= 80) return i;
                }
            }
            return -1;
        }

        internal static string InferCategoryFromRow(string number, string description) {
            string n = (number ?? "").Trim();
            string d = (description ?? "").Trim();
            if (n.Length > 0) {
                if (CylSensorNumRx.IsMatch(n)) return "气缸传感器";
                if (CylNumRx.IsMatch(n)) return "气缸";
                if (ValveNumRx.IsMatch(n)) return "阀片";
                if (GeneralSensorNumRx.IsMatch(n)) return "普通传感器";
                if (OtherElecNumRx.IsMatch(n)) return "其他电气件";
            }
            if (d.Length > 0) {
                if (d.Contains("磁开") || d.Contains("磁性开关") || d.Contains("原位）") || d.Contains("工作位）")) return "气缸传感器";
                if (d.Contains("气缸") || d.Contains("夹爪")) return "气缸";
                if (d.Contains("二位五通") || d.Contains("三位五通") || d.Contains("电磁阀") || d.Contains("先导阀") || d.Contains("空位预留")) return "阀片";
                if (d.Contains("传感器") || d.Contains("检测") || d.Contains("接近开关") || d.Contains("光电")) return "普通传感器";
            }
            return "其他电气件";
        }

        public static bool IsTsdEncrypted(string path) {
            byte[] buf = ReadHeaderBytes(path, 16);
            return buf.Length >= 4 && buf[0] == 0x25 && buf[1] == 0x54 && buf[2] == 0x53 && buf[3] == 0x44; // "%TSD"
        }

        public static bool IsOle2File(string path) {
            byte[] buf = ReadHeaderBytes(path, 8);
            return buf.Length >= 4 && buf[0] == 0xD0 && buf[1] == 0xCF && buf[2] == 0x11 && buf[3] == 0xE0; // OLE2 (.xls / 加密容器)
        }

        static bool IsZipHeader(byte[] buf) {
            return buf != null && buf.Length >= 4 && buf[0] == 0x50 && buf[1] == 0x4B; // "PK"
        }

        static byte[] ReadHeaderBytes(string path, int count) {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new byte[0];
            try {
                byte[] buf = new byte[count];
                int n;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) n = fs.Read(buf, 0, buf.Length);
                if (n <= 0) return new byte[0];
                if (n == count) return buf;
                byte[] trimmed = new byte[n];
                Array.Copy(buf, trimmed, n);
                return trimmed;
            } catch {
                return new byte[0];
            }
        }

        // 区分「OpenXML 解析成功但 BOM 业务校验失败（如重复编号、空清单）」与「ZIP 容器损坏/非标准压缩包」：
        // InvalidDataException 为 sealed 类，故用内部包装异常在 Read() 中还原并直接抛出，避免把非标准 ZIP 的 COM 兜底通道拦死。
        sealed class BomValidationException : Exception {
            public readonly InvalidDataException Original;
            public BomValidationException(InvalidDataException original)
                : base(original != null ? original.Message : "", original) {
                Original = original ?? new InvalidDataException();
            }
            public BomValidationException(string message)
                : this(new InvalidDataException(message)) { }
        }

        // 默认开启 Excel / WPS 官方 COM 只读通道；纯单元测试可临时关闭以验证无 Office 时的兜底提示
        internal static bool EnableComFallback = true;

        public static LineupImport Read(string path, bool allowDuplicates = false) {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("找不到指定的 Lineup Excel 文件。", path);

            byte[] head = ReadHeaderBytes(path, 16);
            bool isTsd = head.Length >= 4 && head[0] == 0x25 && head[1] == 0x54 && head[2] == 0x53 && head[3] == 0x44;
            bool isZip = IsZipHeader(head);
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();

            // 明文 OpenXML（.xlsx / .xlsm 且以 PK 开头）：
            // 若该工作簿当前已在 Excel / WPS 中打开且含有未保存实时编辑，优先经 ROT 读取内存最新内容，
            // 避免同步原表时静默读回磁盘旧版本；未打开或已干净保存时仍走毫秒级 OpenXML 快通道。
            if (!isTsd && isZip && ext != ".xls") {
                if (EnableComFallback) {
                    var liveDirty = LineupExcelComReader.TryReadOpenWorkbookIfDirty(path, allowDuplicates);
                    if (liveDirty != null) return liveDirty;
                }
                try {
                    return ReadOpenXml(path, allowDuplicates);
                } catch (BomValidationException ex) {
                    // 工作簿已成功解包，属于真实业务校验错误（如编号重复/无 BOM 数据行），直接向用户报错不再误切 COM
                    throw ex.Original;
                } catch (InvalidOperationException) {
                    throw;
                } catch {
                    // 非标准压缩包（ZipArchive 抛 InvalidDataException）或文件被独占锁定时，若已禁用 COM 兜底则抛出原错，否则走本机 Excel / WPS 只读通道兜底
                    if (!EnableComFallback) throw;
                }
            }

            // 防止将截断/伪造的极短 %TSD 文件头交给本机表格或加解密驱动导致异常卡死
            if (isTsd && new FileInfo(path).Length < 256) {
                throw new InvalidDataException(
                    "该文件受公司透明加密保护（%TSD-Header%），但文件头不完整或已损坏，无法读取。\n"
                    + "请改在 WPS / Excel 中打开原始文件并复制 LineUP第二版_BOM，回到插件点「更多 ▾ → 导入 / 导出 → 从剪贴板粘贴整张清单」。");
            }
            if (!EnableComFallback) {
                if (isTsd) {
                    throw new InvalidDataException(
                        "该文件受公司透明加密保护（%TSD-Header%），当前未启用本机 Excel / WPS 读取通道。\n"
                        + "请在 WPS / Excel 中打开该文件，复制 LineUP第二版_BOM 后点「更多 ▾ → 导入 / 导出 → 从剪贴板粘贴整张清单」。");
                }
                throw new InvalidDataException("文件不是有效的明文 .xlsx / .xlsm（OpenXML）格式。");
            }

            // 公司透明加密（%TSD-Header%）、旧版 .xls 或其他加密/复合容器：走官方 Excel / WPS COM 只读读取
            return LineupExcelComReader.Read(path, allowDuplicates, isTsd);
        }

        // 面向实际用户导入本地 Lineup 表格的容错入口：
        // 单次读取（避免透明加密 / .xls 走两次 COM 打开），自动合并原表重复编号
        // （保留信息更完整的那条并保留精确原编号以保证回写 VLOOKUP 联动）并把去重列表告知用户。
        public static LineupImport ReadForWorkflow(string path, out List<string> mergedDuplicateNumbers) {
            mergedDuplicateNumbers = new List<string>();
            var raw = Read(path, true);
            DeduplicateImportedRecords(raw, mergedDuplicateNumbers);
            return raw;
        }

        internal static void DeduplicateImportedRecords(LineupImport import, List<string> mergedDuplicateNumbers) {
            if (import == null || import.Records == null) return;
            var byNum = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
            var kept = new List<LineupRecord>(import.Records.Count);
            var dupSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in import.Records) {
                if (r == null) continue;
                string num = (r.Number ?? "").Trim();
                if (num.Length == 0) {
                    kept.Add(r);
                    continue;
                }
                LineupRecord prev;
                if (!byNum.TryGetValue(num, out prev)) {
                    byNum[num] = r;
                    kept.Add(r);
                } else {
                    if (dupSet.Add(num) && mergedDuplicateNumbers != null) mergedDuplicateNumbers.Add(num);
                    // 合并补充缺失字段，保留原始顺序与原 SK 编号（确保嵌回原表时 VLOOKUP 精确命中）
                    if (string.IsNullOrWhiteSpace(prev.Description) && !string.IsNullOrWhiteSpace(r.Description)) prev.Description = r.Description;
                    if (string.IsNullOrWhiteSpace(prev.Model) && !string.IsNullOrWhiteSpace(r.Model)) prev.Model = r.Model;
                    if (string.IsNullOrWhiteSpace(prev.Brand) && !string.IsNullOrWhiteSpace(r.Brand)) prev.Brand = r.Brand;
                    if (string.IsNullOrWhiteSpace(prev.Address) && !string.IsNullOrWhiteSpace(r.Address)) prev.Address = r.Address;
                    if (string.IsNullOrWhiteSpace(prev.Parameters) && !string.IsNullOrWhiteSpace(r.Parameters)) prev.Parameters = r.Parameters;
                    if (string.IsNullOrWhiteSpace(prev.Home) && !string.IsNullOrWhiteSpace(r.Home)) prev.Home = r.Home;
                    if (string.IsNullOrWhiteSpace(prev.Mounting) && !string.IsNullOrWhiteSpace(r.Mounting)) prev.Mounting = r.Mounting;
                    if (string.IsNullOrWhiteSpace(prev.Mechanism) && !string.IsNullOrWhiteSpace(r.Mechanism)) prev.Mechanism = r.Mechanism;
                    if (string.IsNullOrWhiteSpace(prev.Connector) && !string.IsNullOrWhiteSpace(r.Connector)) prev.Connector = r.Connector;
                    if (string.IsNullOrWhiteSpace(prev.Notes) && !string.IsNullOrWhiteSpace(r.Notes)) prev.Notes = r.Notes;
                }
            }
            import.Records = kept;
            var temp = new LineupProject { Records = import.Records, Islands = import.Islands };
            LineupTableData.InferHierarchy(temp);
            import.Islands = temp.Islands;
        }

        static LineupImport ReadOpenXml(string path, bool allowDuplicates) {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
                bytes = new byte[fs.Length];
                int read = 0;
                while (read < bytes.Length) {
                    int n = fs.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            if (!IsZipHeader(bytes)) {
                throw new InvalidDataException("文件不是有效的 .xlsx / .xlsm（OpenXML）格式。");
            }

            using (var ms = new MemoryStream(bytes))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read)) {
                HashSet<int> struckSst;
                var sst = ReadSharedStrings(zip, out struckSst);
                var strikeStyles = ReadStrikethroughStyleIndices(zip);
                var sheets = ReadSheetTargets(zip);
                if (sheets.Count == 0) throw new BomValidationException("工作簿中没有找到任何工作表。");

                var names = sheets.Select(s => s.Key).ToList();
                var order = CandidateBomSheetOrder(names);
                LineupImport result = null;
                BomValidationException firstMissingEx = null;
                foreach (int idx in order) {
                    try {
                        result = ParseBomSheet(zip, sheets[idx].Value, sst, struckSst, strikeStyles, allowDuplicates);
                        break;
                    } catch (BomValidationException ex) {
                        // 编号重复说明已定位到真实 BOM 表，直接抛出不再误扫其他页
                        if (ex.Message != null && ex.Message.IndexOf("编号重复", StringComparison.Ordinal) >= 0) throw;
                        if (firstMissingEx == null) firstMissingEx = ex;
                    }
                }
                if (result == null) {
                    if (firstMissingEx != null) throw firstMissingEx;
                    throw new BomValidationException("未在工作簿中找到可导入的 Lineup 清单数据行（请确认表格含「编号/SK编号」与「描述/型号」表头）。");
                }

                int cadIdx = PickCadSheetIndex(names);
                if (cadIdx >= 0) ReadCadMetadata(zip, sheets[cadIdx].Value, sst, result);

                int logIdx = PickChangelogSheetIndex(names);
                if (logIdx >= 0) ReadChangelogSheet(zip, sheets[logIdx].Value, sst, result);

                return result;
            }
        }

        // 优先找「LineUP第二版_BOM」（允许前后空格），其次包含「第二版」或「BOM」的页签，兜底取第 1 张表
        internal static int PickBomSheetIndex(IList<string> sheetNames) {
            if (sheetNames == null || sheetNames.Count == 0) return -1;
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = (sheetNames[i] ?? "").Trim();
                if (s.IndexOf("第二版", StringComparison.OrdinalIgnoreCase) >= 0) return i;
            }
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = (sheetNames[i] ?? "").Trim();
                if (s.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0) return i;
            }
            return 0;
        }

        // 多页签 BOM 智能探测顺序：首选 PickBomSheetIndex，若该页不含 BOM 表头再依次尝试可能为清单的其他工作表
        internal static List<int> CandidateBomSheetOrder(IList<string> sheetNames) {
            var order = new List<int>();
            if (sheetNames == null || sheetNames.Count == 0) return order;
            var added = new HashSet<int>();
            Action<int> push = i => { if (i >= 0 && i < sheetNames.Count && added.Add(i)) order.Add(i); };

            int primary = PickBomSheetIndex(sheetNames);
            string primaryName = primary >= 0 ? (sheetNames[primary] ?? "").Trim() : "";
            bool primaryExplicit = primaryName.IndexOf("第二版", StringComparison.OrdinalIgnoreCase) >= 0
                || primaryName.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0;
            if (primaryExplicit) push(primary);

            // 其次按常见清单命名优先级排序（排除明显的说明/日志/签字/CAD/配置/时序/工序/互锁页）
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = (sheetNames[i] ?? "").Trim();
                if (IsLikelyNonBomSheet(s)) continue;
                if (s.IndexOf("清单", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("明细", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("器件", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("元件", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("总表", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("lineup", StringComparison.OrdinalIgnoreCase) >= 0) {
                    push(i);
                }
            }
            push(primary);
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = (sheetNames[i] ?? "").Trim();
                if (!IsLikelyNonBomSheet(s)) push(i);
            }
            for (int i = 0; i < sheetNames.Count; i++) push(i);
            return order;
        }

        static bool IsLikelyNonBomSheet(string s) {
            if (string.IsNullOrWhiteSpace(s)) return false;
            return s.IndexOf("说明", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("日志", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("签字", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("CAD", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("位置图", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("配置", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("时序", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("工序", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("互锁", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("封面", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 找「LineUP第三版_CAD」（跳过副本页签），并兼容「第三版-CAD / CAD位置图 / 位置图」等常见变体
        internal static int PickCadSheetIndex(IList<string> sheetNames) {
            if (sheetNames == null || sheetNames.Count == 0) return -1;
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = sheetNames[i] ?? "";
                if (s.IndexOf("第三版_CAD", StringComparison.OrdinalIgnoreCase) >= 0 && !s.Contains("(2)")) return i;
            }
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = sheetNames[i] ?? "";
                if (s.Contains("(2)") || s.IndexOf("备份", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (s.IndexOf("第三版", StringComparison.OrdinalIgnoreCase) >= 0
                    && (s.IndexOf("CAD", StringComparison.OrdinalIgnoreCase) >= 0
                        || s.IndexOf("插图", StringComparison.OrdinalIgnoreCase) >= 0
                        || s.IndexOf("位置图", StringComparison.OrdinalIgnoreCase) >= 0)) return i;
            }
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = sheetNames[i] ?? "";
                if (s.Contains("(2)") || s.IndexOf("备份", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("说明", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("BOM", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("日志", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("签字", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("配置", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("工序", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (s.IndexOf("CAD", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("位置图", StringComparison.OrdinalIgnoreCase) >= 0
                    || s.IndexOf("插图", StringComparison.OrdinalIgnoreCase) >= 0) return i;
            }
            return -1;
        }

        // 找「LineUP更新日志」（跳过副本页签）
        internal static int PickChangelogSheetIndex(IList<string> sheetNames) {
            if (sheetNames == null || sheetNames.Count == 0) return -1;
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = sheetNames[i] ?? "";
                if (s.IndexOf("更新日志", StringComparison.OrdinalIgnoreCase) >= 0 && !s.Contains("(2)")) return i;
            }
            for (int i = 0; i < sheetNames.Count; i++) {
                string s = sheetNames[i] ?? "";
                if (s.IndexOf("日志", StringComparison.OrdinalIgnoreCase) >= 0 && !s.Contains("(2)")) return i;
            }
            return -1;
        }

        // 检测某表格引擎是否未解密、直接把 %TSD 密文头当纯文本读进了单元格
        internal static bool LooksLikeRawTsdGrid(SortedDictionary<int, Dictionary<int, string>> grid) {
            if (grid == null || grid.Count == 0) return false;
            foreach (var rowKv in grid.Take(3)) {
                foreach (var cellKv in rowKv.Value) {
                    string v = (cellKv.Value ?? "").TrimStart();
                    if (v.StartsWith("%TSD", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        internal static bool IsSectionTitle(string text) {
            return MatchSectionIndex(text) >= 0;
        }

        static LineupImport ParseBomSheet(
            ZipArchive zip,
            string entryPath,
            List<string> sst,
            HashSet<int> struckSst,
            HashSet<int> strikeStyles,
            bool allowDuplicates) {
            var doc = LoadXml(zip, entryPath);
            if (doc == null) throw new InvalidDataException("无法读取工作表 XML：" + entryPath);

            var nsm = MakeNsm(doc);
            // 1. 读全部单元格到稀疏表 (row -> col -> value)，并按列记录带删除线的单元格，
            //    等 TryMapBomHeaders 确定真实编号列/描述列后再判定取消行，避免硬编码 A/D 列在列偏移时漏判。
            var grid = new SortedDictionary<int, Dictionary<int, string>>();
            var struckColsByRow = new Dictionary<int, HashSet<int>>();
            foreach (XmlElement rowEl in doc.SelectNodes("//m:sheetData/m:row", nsm)) {
                int r;
                if (!int.TryParse(rowEl.GetAttribute("r"), out r)) continue;
                var rowMap = new Dictionary<int, string>();
                HashSet<int> rowStruckCols = null;
                foreach (XmlElement cEl in rowEl.SelectNodes("m:c", nsm)) {
                    string cref = cEl.GetAttribute("r");
                    int col = ParseColIndex(cref);
                    if (col < 0 || col >= MaxBomCols) continue;
                    bool cellRunStruck;
                    string val = ReadCellValue(cEl, sst, struckSst, nsm, out cellRunStruck);
                    if (!string.IsNullOrEmpty(val)) {
                        rowMap[col] = val;
                        bool cellStyleStruck = false;
                        if (strikeStyles != null && strikeStyles.Count > 0) {
                            int sIdx;
                            if (int.TryParse(cEl.GetAttribute("s"), out sIdx) && strikeStyles.Contains(sIdx)) cellStyleStruck = true;
                        }
                        if (cellStyleStruck || cellRunStruck) {
                            if (rowStruckCols == null) rowStruckCols = new HashSet<int>();
                            rowStruckCols.Add(col);
                        }
                    }
                }
                if (rowStruckCols != null) struckColsByRow[r] = rowStruckCols;
                if (rowMap.Count > 0) grid[r] = rowMap;
            }

            // 2. 收集单列纵向合并单元格
            var merges = new List<LineupCellMerge>();
            foreach (XmlElement mc in doc.SelectNodes("//m:mergeCells/m:mergeCell", nsm)) {
                string rref = mc.GetAttribute("ref");
                int r1, c1, r2, c2;
                if (!ParseRange(rref, out r1, out c1, out r2, out c2)) continue;
                if (c1 == c2 && r2 > r1 && c1 < MaxBomCols) {
                    merges.Add(new LineupCellMerge { R1 = r1, C1 = c1, R2 = r2, C2 = c2 });
                }
            }

            // 仅把 ParseBomGrid 的业务校验异常包装为 BomValidationException，避免 LoadXml 失败（坏包）被误判为业务错而阻断 COM 兜底
            try {
                return ParseBomGrid(grid, merges, allowDuplicates, null, struckColsByRow);
            } catch (InvalidDataException ex) {
                throw new BomValidationException(ex);
            }
        }

        // OpenXML 与 Excel/WPS COM 两条通道共用的 BOM 稀疏网格解析器
        internal static LineupImport ParseBomGrid(
            SortedDictionary<int, Dictionary<int, string>> grid,
            IEnumerable<LineupCellMerge> merges,
            bool allowDuplicates,
            HashSet<int> struckRows = null,
            Dictionary<int, HashSet<int>> struckColsByRow = null) {
            if (grid == null) grid = new SortedDictionary<int, Dictionary<int, string>>();

            // 1. 展开纵向合并单元格（安装方式列阀岛/汇流排、机构名称、备注列模块名等）
            if (merges != null) {
                foreach (var m in merges) {
                    if (m == null || m.C1 != m.C2 || m.R2 <= m.R1 || m.C1 < 0 || m.C1 >= MaxBomCols) continue;
                    Dictionary<int, string> headRow;
                    string topVal;
                    if (!grid.TryGetValue(m.R1, out headRow) || !headRow.TryGetValue(m.C1, out topVal) || string.IsNullOrWhiteSpace(topVal)) continue;
                    for (int rr = m.R1 + 1; rr <= m.R2; rr++) {
                        Dictionary<int, string> targetRow;
                        if (!grid.TryGetValue(rr, out targetRow)) continue; // 空行不填，避免凭空造数据行
                        if (!targetRow.ContainsKey(m.C1) || string.IsNullOrWhiteSpace(targetRow[m.C1])) targetRow[m.C1] = topVal;
                    }
                }
            }

            // 2. 逐行解析五大类目与列映射
            var result = new LineupImport();
            int[] mapping = null; // index in LineupTableData.Headers (0..10) -> Excel col index (0-based, -1 = absent)
            string category = "";

            foreach (var kv in grid) {
                var rowMap = kv.Value;
                Func<int, string> getCol = c => {
                    string v; return (c >= 0 && rowMap.TryGetValue(c, out v)) ? v.Trim() : "";
                };

                // 检测表头行（同时兼容公司 V3.0 中英双语模板表头如「SK编号No.」「型号\nModel number」与旧版纯中文表头）
                if (mapping == null) {
                    var candidate = TryMapBomHeaders(rowMap);
                    if (candidate != null) {
                        mapping = candidate;
                        continue;
                    }
                }

                // 分区标题兼容首列留白偏移：优先取已映射编号列，其次取本行首个非空格
                string leadText = (mapping != null && mapping[0] >= 0) ? getCol(mapping[0]) : getCol(0);
                if (leadText.Length == 0) {
                    foreach (var cell in rowMap.OrderBy(c => c.Key)) {
                        string tv = (cell.Value ?? "").Trim();
                        if (tv.Length > 0) { leadText = tv; break; }
                    }
                }
                int secIdx = MatchSectionIndex(leadText);
                // 中文简写分区标题（不含英文标准前缀）时，确认本行没有型号与描述再判定为分区栏，防止误判数据行
                if (secIdx >= 0 && Array.FindIndex(SectionPrefixes, p => leadText.StartsWith(p, StringComparison.OrdinalIgnoreCase)) < 0
                    && mapping != null
                    && ((mapping[4] >= 0 && !string.IsNullOrWhiteSpace(getCol(mapping[4])))
                        || (mapping[3] >= 0 && !string.IsNullOrWhiteSpace(getCol(mapping[3])) && !string.Equals(getCol(mapping[3]), leadText, StringComparison.OrdinalIgnoreCase)))) {
                    secIdx = -1;
                }
                if (secIdx >= 0) {
                    category = LineupTableData.Categories[secIdx];
                    var secCells = new string[11];
                    for (int i = 0; i < 11; i++) secCells[i] = mapping != null ? getCol(mapping[i]) : getCol(i);
                    result.Sections.Add(new LineupSection { Category = category, Cells = secCells });
                    continue;
                }

                if (mapping == null) continue;
                // 跳过按公司规范加了删除线的“取消元件”历史留档行，避免二次导入时复活已取消器件
                if (struckRows != null && struckRows.Contains(kv.Key)) continue;
                if (struckColsByRow != null) {
                    HashSet<int> sc;
                    if (struckColsByRow.TryGetValue(kv.Key, out sc)
                        && ((mapping[0] >= 0 && sc.Contains(mapping[0])) || (mapping[3] >= 0 && sc.Contains(mapping[3])))) {
                        continue;
                    }
                }

                var vals = new string[11];
                for (int i = 0; i < 11; i++) {
                    bool singleLine = (i == 0 || i == 1 || i == 5 || i == 6 || i == 8);
                    vals[i] = CleanBomCell(getCol(mapping[i]), singleLine);
                }
                // 把 "/"、"-"、"无"、"预留"、"备用" 等非编号占位符视为空编号，避免原表占位行触发误报重复
                if (vals[0].Length > 0 && IsPlaceholderNumber(vals[0])) vals[0] = "";
                // 跳过完全空白或只有纵向合并传下来的安装方式/备注、却没有编号/描述/型号的纯空行
                if (string.IsNullOrWhiteSpace(vals[0]) && string.IsNullOrWhiteSpace(vals[3]) && string.IsNullOrWhiteSpace(vals[4])) continue;
                // 跳过双语副表头行或表格中途重复出现的打印表头行
                if (IsRepeatedHeaderRow(vals)) continue;

                // 若表格省略了五大分区标题栏，按编号规则与描述自动归入五类，确保精简表也能顺利导入
                string rowCategory = string.IsNullOrEmpty(category) ? InferCategoryFromRow(vals[0], vals[3]) : category;
                var rec = new LineupRecord { Category = rowCategory };
                LineupTableData.SetCells(rec, vals);
                result.Records.Add(rec);
            }

            if (result.Records.Count == 0) throw new InvalidDataException("未在工作簿中找到可导入的 LineUP第二版_BOM 数据行。");
            if (!allowDuplicates) LineupTableData.RejectDuplicates(result.Records);

            // 临时项目用于推断阀岛配置
            var temp = new LineupProject { Records = result.Records };
            LineupTableData.InferHierarchy(temp);
            result.Islands = temp.Islands;
            return result;
        }

        // 将单行单元格映射为 LineupTableData.Headers（0..10）对应的列下标；要求含「编号」且含「型号」或「描述」。
        // 按精确度权重优选（例如「SK编号」优先于左侧「No.」序号列，避免手工表带序号列时 SK 编号错读成 1/2/3）。
        internal static int[] TryMapBomHeaders(Dictionary<int, string> rowMap) {
            int[] map = new int[LineupTableData.Headers.Length];
            int[] scores = new int[LineupTableData.Headers.Length];
            for (int i = 0; i < map.Length; i++) map[i] = -1;

            foreach (var cell in rowMap.OrderBy(kv => kv.Key)) {
                int sc;
                int fieldIdx = LineupTableData.MatchBomHeaderFieldScored(cell.Value, out sc);
                if (fieldIdx >= 0 && (map[fieldIdx] < 0 || sc > scores[fieldIdx])) {
                    map[fieldIdx] = cell.Key;
                    scores[fieldIdx] = sc;
                }
            }
            if (map[0] < 0 || (map[4] < 0 && map[3] < 0)) return null;
            return map;
        }

        // 快速判断某个命中表头的稀疏网格中是否至少包含 1 条有效 BOM 数据行（供 COM 多页签探测跳过空白模板表）
        internal static bool HasCandidateBomDataRow(SortedDictionary<int, Dictionary<int, string>> grid, int headerRow, int[] colMapping) {
            if (grid == null || colMapping == null) return false;
            foreach (var kv in grid) {
                if (kv.Key <= headerRow) continue;
                var row = kv.Value;
                if (row == null || row.Count == 0) continue;
                string num = "", desc = "", model = "";
                if (colMapping[0] >= 0) row.TryGetValue(colMapping[0], out num);
                if (colMapping[3] >= 0) row.TryGetValue(colMapping[3], out desc);
                if (colMapping[4] >= 0) row.TryGetValue(colMapping[4], out model);
                num = CleanBomCell(num, true);
                desc = CleanBomCell(desc, false);
                model = CleanBomCell(model, false);
                if (num.Length > 0 && IsSectionTitle(num)) continue;
                if (num.Length > 0 && IsPlaceholderNumber(num)) num = "";
                if (num.Length == 0 && desc.Length == 0 && model.Length == 0) continue;
                var vals = new string[11];
                vals[0] = num; vals[3] = desc; vals[4] = model;
                if (IsRepeatedHeaderRow(vals)) continue;
                return true;
            }
            return false;
        }

        static void ReadCadMetadata(ZipArchive zip, string entryPath, List<string> sst, LineupImport result) {
            try {
                var doc = LoadXml(zip, entryPath);
                if (doc == null) return;
                var nsm = MakeNsm(doc);
                var cadGrid = new SortedDictionary<int, Dictionary<int, string>>();
                for (int r = 1; r <= 5; r++) {
                    var rowEl = doc.SelectSingleNode("//m:sheetData/m:row[@r='" + r + "']", nsm) as XmlElement;
                    if (rowEl == null) continue;
                    var cells = new Dictionary<int, string>();
                    foreach (XmlElement cEl in rowEl.SelectNodes("m:c", nsm)) {
                        int col = ParseColIndex(cEl.GetAttribute("r"));
                        string v = ReadCellValue(cEl, sst, nsm).Trim();
                        if (col >= 0 && v.Length > 0) cells[col] = v;
                    }
                    if (cells.Count > 0) cadGrid[r] = cells;
                }
                ApplyCadMetadataRows(cadGrid, result);
            } catch { }
        }

        internal static void ApplyCadMetadataRows(SortedDictionary<int, Dictionary<int, string>> cadGrid, LineupImport result) {
            if (cadGrid == null || result == null) return;
            foreach (var rowKv in cadGrid) {
                var cells = rowKv.Value;
                foreach (var kv in cells) {
                    string label = (kv.Value ?? "").Trim();
                    string nextVal;
                    if (!cells.TryGetValue(kv.Key + 1, out nextVal)) continue;
                    nextVal = (nextVal ?? "").Trim();
                    if (nextVal.Length == 0) continue;
                    if (label.Contains("项目编号") && string.IsNullOrEmpty(result.ProjectCode)) result.ProjectCode = nextVal;
                    else if (label.Contains("工位号") && string.IsNullOrEmpty(result.StationCode)) result.StationCode = nextVal;
                    else if (label.Contains("线体号") && string.IsNullOrEmpty(result.LineCode)) result.LineCode = nextVal;
                }
            }
        }

        static void ReadChangelogSheet(ZipArchive zip, string entryPath, List<string> sst, LineupImport result) {
            try {
                var doc = LoadXml(zip, entryPath);
                if (doc == null) return;
                var nsm = MakeNsm(doc);
                var logGrid = new SortedDictionary<int, Dictionary<int, string>>();
                foreach (XmlElement rowEl in doc.SelectNodes("//m:sheetData/m:row", nsm)) {
                    int r;
                    if (!int.TryParse(rowEl.GetAttribute("r"), out r) || r > 200) continue;
                    var cells = new Dictionary<int, string>();
                    foreach (XmlElement cEl in rowEl.SelectNodes("m:c", nsm)) {
                        int col = ParseColIndex(cEl.GetAttribute("r"));
                        if (col < 0 || col >= 12) continue;
                        string v = ReadCellValue(cEl, sst, nsm).Trim();
                        if (v.Length > 0) cells[col] = v;
                    }
                    if (cells.Count > 0) logGrid[r] = cells;
                }
                ParseChangelogGrid(logGrid, result);
            } catch { }
        }

        // OpenXML 与 Excel/WPS COM 共用的「LineUP更新日志」解析器
        internal static void ParseChangelogGrid(SortedDictionary<int, Dictionary<int, string>> logGrid, LineupImport result) {
            if (logGrid == null || result == null || logGrid.Count == 0) return;

            int dateCol = -1, verCol = -1, modelDateCol = -1, contentCol = -1, notesCol = -1, designerCol = -1, editorCol = -1, approverCol = -1;
            int headerRow = -1;

            foreach (var rowKv in logGrid) {
                var cells = rowKv.Value;
                int dc = -1, vc = -1, mdc = -1, cc = -1, nc = -1, desc = -1, edc = -1, apc = -1;
                foreach (var kv in cells) {
                    string t = Regex.Replace((kv.Value ?? "").Trim(), @"\s+", "");
                    if (t.Length == 0) continue;
                    if (t.Contains("数模") && t.Contains("日期")) mdc = kv.Key;
                    else if (t == "日期" || (t.Contains("日期") && dc < 0)) dc = kv.Key;
                    else if (t.Contains("版本")) vc = kv.Key;
                    else if (t.Contains("更新内容") || t == "内容") cc = kv.Key;
                    else if (t.Contains("备注")) nc = kv.Key;
                    else if (t.Contains("设计")) desc = kv.Key;
                    else if (t.Contains("更新人") || t.Contains("编辑")) edc = kv.Key;
                    else if (t.Contains("确认")) apc = kv.Key;
                }
                if (vc >= 0 && (cc >= 0 || dc >= 0)) {
                    headerRow = rowKv.Key;
                    dateCol = dc; verCol = vc; modelDateCol = mdc; contentCol = cc;
                    notesCol = nc; designerCol = desc; editorCol = edc; approverCol = apc;
                    break;
                }
            }
            if (headerRow < 0) return;

            foreach (var rowKv in logGrid) {
                if (rowKv.Key <= headerRow) continue;
                var cells = rowKv.Value;
                Func<int, string> get = c => {
                    string v; return (c >= 0 && cells.TryGetValue(c, out v)) ? CleanLogCell(v) : "";
                };
                string c0 = get(0);
                if (c0.Length == 0) {
                    foreach (var cell in cells.OrderBy(c => c.Key)) {
                        string tv = CleanLogCell(cell.Value);
                        if (tv.Length > 0) { c0 = tv; break; }
                    }
                }
                if (c0.StartsWith("备注", StringComparison.Ordinal)) break;

                string date = LineupRevision.NormalizeDateString(get(dateCol));
                string ver = get(verCol);
                string mDate = LineupRevision.NormalizeDateString(get(modelDateCol));
                string content = get(contentCol);
                string notes = get(notesCol);
                string designer = get(designerCol);
                string editor = get(editorCol);
                string approver = get(approverCol);

                // 跳过只带预填序号的空白占位行
                if (date.Length == 0 && ver.Length == 0 && mDate.Length == 0 && content.Length == 0
                    && notes.Length == 0 && designer.Length == 0 && editor.Length == 0 && approver.Length == 0) continue;

                result.ChangeLogs.Add(new LineupChangeLog {
                    Date = date, Version = ver, ModelDate = mDate, Content = content,
                    Notes = notes, Designer = designer, Editor = editor, Approver = approver
                });
                if (ver.Length > 0) result.LatestRevision = ver;
                if (designer.Length > 0) result.LatestDesigner = designer;
                if (editor.Length > 0) result.LatestEditor = editor;
            }
        }

        static string CleanLogCell(string raw) {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            // 过滤 WPS 单元格嵌图公式残留（如 =DISPIMG("ID_...",1)）
            string s = Regex.Replace(raw, @"=?\[?=?DISPIMG\([^\)]*\)\]?", "", RegexOptions.IgnoreCase).Trim();
            return s;
        }

        static bool IsXmlBoolTrue(string val, bool defaultWhenEmpty) {
            if (string.IsNullOrWhiteSpace(val)) return defaultWhenEmpty;
            string v = val.Trim();
            if (v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        static HashSet<int> ReadStrikethroughStyleIndices(ZipArchive zip) {
            var res = new HashSet<int>();
            try {
                var doc = LoadXml(zip, "xl/styles.xml");
                if (doc == null) return res;
                var nsm = MakeNsm(doc);
                var strikeFonts = new HashSet<int>();
                var fontNodes = doc.SelectNodes("//m:fonts/m:font", nsm);
                if (fontNodes != null) {
                    for (int i = 0; i < fontNodes.Count; i++) {
                        // ECMA-376 §18.4.10：<strike val="0"/> 或 <strike val="false"/> 表示显式关闭删除线，不能误判为删除线
                        var strikeEl = fontNodes[i].SelectSingleNode("m:strike", nsm) as XmlElement;
                        if (strikeEl != null && IsXmlBoolTrue(strikeEl.GetAttribute("val"), true)) strikeFonts.Add(i);
                    }
                }
                if (strikeFonts.Count == 0) return res;
                var xfNodes = doc.SelectNodes("//m:cellXfs/m:xf", nsm);
                if (xfNodes != null) {
                    for (int i = 0; i < xfNodes.Count; i++) {
                        var el = xfNodes[i] as XmlElement;
                        if (el == null) continue;
                        string applyFont = el.GetAttribute("applyFont");
                        if (!string.IsNullOrEmpty(applyFont) && !IsXmlBoolTrue(applyFont, true)) continue;
                        int fid;
                        if (int.TryParse(el.GetAttribute("fontId"), out fid) && strikeFonts.Contains(fid)) {
                            res.Add(i);
                        }
                    }
                }
            } catch { }
            return res;
        }

        static List<string> ReadSharedStrings(ZipArchive zip, out HashSet<int> struckIndices) {
            var list = new List<string>();
            struckIndices = new HashSet<int>();
            var doc = LoadXml(zip, "xl/sharedStrings.xml");
            if (doc == null) return list;
            var nsm = MakeNsm(doc);
            int idx = 0;
            foreach (XmlElement si in doc.SelectNodes("//m:si", nsm)) {
                var sb = new StringBuilder();
                // 仅读取 m:t 与富文本 m:r/m:t，严格排除东亚输入法 <rPh><t> 拼音/注音假名节点，避免把拼音拼进正文
                var directT = si.SelectNodes("m:t", nsm);
                if (directT != null && directT.Count > 0) {
                    foreach (XmlNode t in directT) sb.Append(t.InnerText);
                } else {
                    var runs = si.SelectNodes("m:r", nsm);
                    bool anyTextRun = false;
                    bool allTextRunsStruck = true;
                    if (runs != null) {
                        foreach (XmlElement r in runs) {
                            var rt = r.SelectSingleNode("m:t", nsm);
                            string rtxt = rt != null ? (rt.InnerText ?? "") : "";
                            sb.Append(rtxt);
                            if (!string.IsNullOrWhiteSpace(rtxt)) {
                                anyTextRun = true;
                                var strikeEl = r.SelectSingleNode("m:rPr/m:strike", nsm) as XmlElement;
                                if (strikeEl == null || !IsXmlBoolTrue(strikeEl.GetAttribute("val"), true)) allTextRunsStruck = false;
                            }
                        }
                    }
                    if (anyTextRun && allTextRunsStruck) struckIndices.Add(idx);
                }
                list.Add(sb.ToString());
                idx++;
            }
            return list;
        }

        static string NormalizeZipPath(string baseDir, string target) {
            string p = (target ?? "").Replace('\\', '/').Trim();
            if (p.IndexOf('%') >= 0) {
                try { p = Uri.UnescapeDataString(p); } catch { }
            }
            bool rooted = p.StartsWith("/", StringComparison.Ordinal);
            p = p.TrimStart('/');
            string combined = rooted ? p : (string.IsNullOrEmpty(baseDir) ? p : baseDir.TrimEnd('/') + "/" + p);
            var stack = new List<string>();
            foreach (var seg in combined.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)) {
                if (seg == ".") continue;
                if (seg == "..") {
                    if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                    continue;
                }
                stack.Add(seg);
            }
            return string.Join("/", stack.ToArray());
        }

        static List<KeyValuePair<string, string>> ReadSheetTargets(ZipArchive zip) {
            var res = new List<KeyValuePair<string, string>>();
            var wb = LoadXml(zip, "xl/workbook.xml");
            var rels = LoadXml(zip, "xl/_rels/workbook.xml.rels");
            if (wb == null || rels == null) return res;

            var relMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (XmlElement el in rels.DocumentElement.ChildNodes.OfType<XmlElement>()) {
                string id = el.GetAttribute("Id");
                string target = el.GetAttribute("Target");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target)) relMap[id] = target;
            }

            var nsm = MakeNsm(wb);
            foreach (XmlElement sh in wb.SelectNodes("//m:sheets/m:sheet", nsm)) {
                string name = sh.GetAttribute("name");
                string rid = sh.GetAttribute("id", NsRel);
                string target;
                if (string.IsNullOrEmpty(rid) || !relMap.TryGetValue(rid, out target)) continue;
                string norm = NormalizeZipPath("xl", target);
                res.Add(new KeyValuePair<string, string>(name, norm));
            }
            return res;
        }

        static string ReadCellValue(XmlElement cEl, List<string> sst, XmlNamespaceManager nsm) {
            bool ignored;
            return ReadCellValue(cEl, sst, null, nsm, out ignored);
        }

        static string ReadCellValue(XmlElement cEl, List<string> sst, HashSet<int> struckSst, XmlNamespaceManager nsm, out bool runStruck) {
            runStruck = false;
            string t = cEl.GetAttribute("t");
            // 公式错误值（#N/A、#REF!、#VALUE! 等）与 COM 通道保持一致过滤为空，避免污染编号/型号
            if (t == "e") return "";
            if (t == "inlineStr") {
                var sb = new StringBuilder();
                var directT = cEl.SelectNodes("m:is/m:t", nsm);
                if (directT != null && directT.Count > 0) {
                    foreach (XmlNode tn in directT) sb.Append(tn.InnerText);
                } else {
                    var runs = cEl.SelectNodes("m:is/m:r", nsm);
                    bool anyText = false, allStruck = true;
                    if (runs != null) {
                        foreach (XmlElement r in runs) {
                            var rt = r.SelectSingleNode("m:t", nsm);
                            string rtxt = rt != null ? (rt.InnerText ?? "") : "";
                            sb.Append(rtxt);
                            if (!string.IsNullOrWhiteSpace(rtxt)) {
                                anyText = true;
                                var strikeEl = r.SelectSingleNode("m:rPr/m:strike", nsm) as XmlElement;
                                if (strikeEl == null || !IsXmlBoolTrue(strikeEl.GetAttribute("val"), true)) allStruck = false;
                            }
                        }
                    }
                    if (anyText && allStruck) runStruck = true;
                }
                return sb.ToString();
            }
            var vEl = cEl.SelectSingleNode("m:v", nsm);
            if (vEl == null) return "";
            string raw = vEl.InnerText ?? "";
            if (t == "s") {
                int idx;
                if (int.TryParse(raw, out idx) && idx >= 0 && idx < sst.Count) {
                    if (struckSst != null && struckSst.Contains(idx)) runStruck = true;
                    return sst[idx];
                }
                return "";
            }
            if (t == "b") {
                return (raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase)) ? "TRUE" : "FALSE";
            }
            return raw;
        }

        static XmlDocument LoadXml(ZipArchive zip, string path) {
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            var doc = new XmlDocument { XmlResolver = null };
            using (var s = entry.Open()) doc.Load(s);
            return doc;
        }

        static XmlNamespaceManager MakeNsm(XmlDocument doc) {
            var nsm = new XmlNamespaceManager(doc.NameTable);
            nsm.AddNamespace("m", NsMain);
            nsm.AddNamespace("r", NsRel);
            return nsm;
        }

        static int ParseColIndex(string cellRef) {
            if (string.IsNullOrEmpty(cellRef)) return -1;
            int col = 0;
            for (int i = 0; i < cellRef.Length; i++) {
                char c = cellRef[i];
                if (c >= 'A' && c <= 'Z') col = col * 26 + (c - 'A' + 1);
                else if (c >= 'a' && c <= 'z') col = col * 26 + (c - 'a' + 1);
                else break;
            }
            return col - 1;
        }

        static bool ParseRange(string rangeRef, out int r1, out int c1, out int r2, out int c2) {
            r1 = c1 = r2 = c2 = -1;
            if (string.IsNullOrEmpty(rangeRef)) return false;
            var m = Regex.Match(rangeRef, @"^([A-Z]+)([0-9]+):([A-Z]+)([0-9]+)$", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            c1 = ParseColIndex(m.Groups[1].Value);
            r1 = int.Parse(m.Groups[2].Value);
            c2 = ParseColIndex(m.Groups[3].Value);
            r2 = int.Parse(m.Groups[4].Value);
            return c1 >= 0 && c2 >= 0 && r1 > 0 && r2 > 0;
        }
    }
}
