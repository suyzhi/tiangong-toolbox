using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TianGongCadSuite {
    // 按源装配体 / 扫描文件夹记住出清单表头字段、导出位置与明细行状态（纯逻辑，不依赖 CAD / WinForms）。
    // 存在 %LOCALAPPDATA%\TianGongCadSuite\quickbom-memory.tsv，最多保留最近 60 个装配/文件夹记录。
    public sealed class BomRowMemory {
        public string ModelPath = "";
        public bool Selected = true;
        public bool IncludeInCodeRequest = true;
        public int Category = 4;
        public bool CategoryManual;
        public string Material = "";
        public bool MaterialOverridden;
        public string CadMaterial = "";
        public int Quantity = 1;
        public bool QuantityBlank;
        public bool QuantityOverridden;
        public int CadOccCount = 1;
        public string ChangeReason = "正常设计";
        public bool ChangeReasonOverridden;
        public string CadChangeReason = "正常设计";
        public string Remark = "";
        public bool RemarkOverridden;
        public string CadRemark = "";
        public string Code = "";
        public bool CodeOverridden;
        public string CadCode = "";
        public string LookupDrawingNo = "";
        public string LookupPartName = "";
        public string TagCode = "";
    }

    public sealed class BomSourceMemory {
        public string SourceKey = "";
        public long UpdatedUtcTicks;
        public string Customer = "";
        public string ProjectCode = "";
        public string ProjectName = "";
        public string LineNo = "";
        public string StationNo = "";
        public string SequenceNo = "01";
        public string MechanismNo = "";
        public string ListTitle = "";
        public string EngineerRegion = "上海";
        public string EngineerName = "";
        public string IssueDate = "";
        public bool IssueDateCustom;
        public string DeliveryDate = "";
        public string OutputBaseDir = "";
        public string OutputFolder = "";
        public bool OutputManuallyEdited;
        public readonly Dictionary<string, BomRowMemory> Rows = new Dictionary<string, BomRowMemory>(StringComparer.OrdinalIgnoreCase);
    }

    public static class BomMemoryStore {
        public const string FileName = "quickbom-memory.tsv";
        public const int MaxEntries = 60;
        static readonly object sync = new object();

        public static string DefaultPath() {
            return SettingsFile.PathOf(FileName);
        }

        public static string NormalizeKey(string path) {
            string s = (path ?? "").Trim();
            if (s.Length == 0) return "";
            try {
                string full = Path.GetFullPath(s);
                string root = Path.GetPathRoot(full) ?? "";
                string trimmed = full.TrimEnd('\\', '/');
                if (trimmed.Length == 0) return root;
                if (root.Length > 0 && string.Equals(trimmed + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase)) {
                    return root;
                }
                return trimmed;
            } catch {
                return s.TrimEnd('\\', '/');
            }
        }

        public static BomSourceMemory Capture(
            string sourcePath,
            BomHeader header,
            bool issueDateCustom,
            string outputBaseDir,
            string outputFolder,
            bool outputManuallyEdited,
            IList<BomItem> items) {
            string key = NormalizeKey(sourcePath);
            if (key.Length == 0) return null;
            header = header ?? new BomHeader();
            var mem = new BomSourceMemory {
                SourceKey = key,
                UpdatedUtcTicks = DateTime.UtcNow.Ticks,
                Customer = (header.Customer ?? "").Trim(),
                ProjectCode = (header.ProjectCode ?? "").Trim(),
                ProjectName = (header.ProjectName ?? "").Trim(),
                LineNo = (header.LineNo ?? "").Trim(),
                StationNo = (header.StationNo ?? "").Trim(),
                SequenceNo = (header.SequenceNo ?? "").Trim(),
                MechanismNo = (header.MechanismNo ?? "").Trim(),
                ListTitle = (header.ListTitle ?? "").Trim(),
                EngineerRegion = (header.EngineerRegion ?? "").Trim(),
                EngineerName = (header.EngineerName ?? "").Trim(),
                IssueDate = header.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                IssueDateCustom = issueDateCustom,
                DeliveryDate = header.DeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                OutputBaseDir = NormalizeKey(outputBaseDir),
                OutputFolder = (outputFolder ?? "").Trim(),
                OutputManuallyEdited = outputManuallyEdited
            };
            if (items != null) {
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i];
                    if (it == null) continue;
                    string mk = NormalizeKey(it.ModelPath);
                    if (mk.Length == 0 || mem.Rows.ContainsKey(mk)) continue;
                    string curMat = (it.Material ?? "").Trim();
                    string baseMat = (it.BaselineMaterial ?? "").Trim();
                    string curChange = (it.ChangeReason ?? "").Trim();
                    string baseChange = (it.BaselineChangeReason ?? "").Trim();
                    string curRemark = (it.Remark ?? "").Trim();
                    string baseRemark = (it.BaselineRemark ?? "").Trim();
                    string curCode = (it.Code ?? "").Trim();
                    string baseCode = (it.BaselineCode ?? "").Trim();
                    int occ = Math.Max(1, it.OccCount);
                    bool qtyOver = !it.QuantityBlank && string.IsNullOrEmpty(it.QuantityInvalid)
                        && it.PropQuantity == 0 && it.Quantity > 0 && it.Quantity != occ;
                    mem.Rows[mk] = new BomRowMemory {
                        ModelPath = mk,
                        Selected = it.Selected,
                        IncludeInCodeRequest = it.IncludeInCodeRequest,
                        Category = it.Category >= 1 && it.Category <= 8 ? it.Category : 4,
                        CategoryManual = it.CategoryManual,
                        Material = curMat,
                        MaterialOverridden = !string.Equals(curMat, baseMat, StringComparison.Ordinal),
                        CadMaterial = baseMat,
                        Quantity = it.Quantity,
                        QuantityBlank = it.QuantityBlank,
                        QuantityOverridden = qtyOver,
                        CadOccCount = occ,
                        ChangeReason = curChange,
                        ChangeReasonOverridden = !string.Equals(curChange, baseChange, StringComparison.Ordinal),
                        CadChangeReason = baseChange,
                        Remark = curRemark,
                        RemarkOverridden = !string.Equals(curRemark, baseRemark, StringComparison.Ordinal),
                        CadRemark = baseRemark,
                        Code = curCode,
                        CodeOverridden = !string.Equals(curCode, baseCode, StringComparison.Ordinal),
                        CadCode = baseCode,
                        LookupDrawingNo = (it.LookupDrawingNo ?? "").Trim(),
                        LookupPartName = (it.LookupPartName ?? "").Trim(),
                        TagCode = (it.TagCode ?? "").Trim()
                    };
                }
            }
            return mem;
        }

        public static void ApplyHeader(
            BomSourceMemory mem,
            BomHeader header,
            out bool issueDateCustom,
            out string outputBaseDir,
            out string outputFolder,
            out bool outputManuallyEdited) {
            issueDateCustom = false;
            outputBaseDir = "";
            outputFolder = "";
            outputManuallyEdited = false;
            if (mem == null || header == null) return;

            header.Customer = mem.Customer ?? "";
            header.LineNo = mem.LineNo ?? "";
            header.StationNo = mem.StationNo ?? "";
            header.SequenceNo = mem.SequenceNo ?? "";
            header.EngineerRegion = mem.EngineerRegion ?? "";

            // 由模型属性推断的 5 项：记忆里有值时恢复用户上次填写，记忆为空则保留本次新推断出的值
            if (!string.IsNullOrWhiteSpace(mem.ProjectCode)) header.ProjectCode = mem.ProjectCode;
            if (!string.IsNullOrWhiteSpace(mem.ProjectName)) header.ProjectName = mem.ProjectName;
            if (!string.IsNullOrWhiteSpace(mem.MechanismNo)) header.MechanismNo = mem.MechanismNo;
            if (!string.IsNullOrWhiteSpace(mem.ListTitle)) header.ListTitle = mem.ListTitle;
            if (!string.IsNullOrWhiteSpace(mem.EngineerName)) header.EngineerName = mem.EngineerName;

            DateTime dt;
            if (mem.IssueDateCustom && TryParseIsoDate(mem.IssueDate, out dt)) {
                header.IssueDate = dt;
                issueDateCustom = true;
            } else {
                header.IssueDate = DateTime.Today;
                issueDateCustom = false;
            }
            if (TryParseIsoDate(mem.DeliveryDate, out dt)) {
                header.DeliveryDate = dt;
            }

            outputBaseDir = mem.OutputBaseDir ?? "";
            outputFolder = mem.OutputFolder ?? "";
            outputManuallyEdited = mem.OutputManuallyEdited && outputFolder.Length > 0;
        }

        public static int ApplyRows(BomSourceMemory mem, IList<BomItem> items) {
            if (mem == null || mem.Rows.Count == 0 || items == null) return 0;
            int matched = 0;
            for (int i = 0; i < items.Count; i++) {
                var it = items[i];
                if (it == null) continue;
                string mk = NormalizeKey(it.ModelPath);
                BomRowMemory rm;
                if (mk.Length == 0 || !mem.Rows.TryGetValue(mk, out rm) || rm == null) continue;
                matched++;

                bool isDraftOnly = string.Equals(it.ModelExt, ".dft", StringComparison.OrdinalIgnoreCase);
                it.Selected = !isDraftOnly && rm.Selected;
                it.IncludeInCodeRequest = rm.IncludeInCodeRequest;

                // 若零件属性卡本身没有显式八大类，才恢复上次在表格里手动指定的八大类
                if (rm.CategoryManual && !it.CategoryManual && rm.Category >= 1 && rm.Category <= 8) {
                    it.Category = rm.Category;
                    it.CategoryManual = true;
                    it.CategoryReason = "记忆（上次手动指定）";
                }

                // 仅当 CAD 侧该字段与上次记录的基线一致时才恢复表格手动覆写，避免覆盖用户在天工里刚改过的新值
                bool needReclassify = false;
                string cadBaseMat = it.BaselineMaterialLoaded ? (it.BaselineMaterial ?? "").Trim() : (it.Material ?? "").Trim();
                if (rm.MaterialOverridden && string.Equals(cadBaseMat, rm.CadMaterial ?? "", StringComparison.Ordinal)) {
                    it.Material = rm.Material ?? "";
                    needReclassify = true;
                }
                if (it.PropQuantity == 0) {
                    if (rm.QuantityBlank) {
                        it.Quantity = 0;
                        it.QuantityBlank = true;
                        it.QuantityInvalid = "";
                    } else if (rm.QuantityOverridden && rm.Quantity > 0 && Math.Max(1, it.OccCount) == Math.Max(1, rm.CadOccCount)) {
                        it.Quantity = rm.Quantity;
                        it.QuantityBlank = false;
                        it.QuantityInvalid = "";
                    }
                }
                if (rm.ChangeReasonOverridden && string.Equals((it.ChangeReason ?? "").Trim(), rm.CadChangeReason ?? "", StringComparison.Ordinal)) {
                    it.ChangeReason = rm.ChangeReason ?? "";
                }
                if (rm.RemarkOverridden && string.Equals((it.Remark ?? "").Trim(), rm.CadRemark ?? "", StringComparison.Ordinal)) {
                    it.Remark = rm.Remark ?? "";
                }
                if (rm.CodeOverridden && string.Equals((it.Code ?? "").Trim(), rm.CadCode ?? "", StringComparison.Ordinal)) {
                    it.Code = rm.Code ?? "";
                }
                if (!string.IsNullOrEmpty(rm.LookupDrawingNo)) it.LookupDrawingNo = rm.LookupDrawingNo;
                if (!string.IsNullOrEmpty(rm.LookupPartName)) it.LookupPartName = rm.LookupPartName;
                if (!string.IsNullOrEmpty(rm.TagCode)) it.TagCode = rm.TagCode;

                if (needReclassify && !it.CategoryManual && !isDraftOnly) {
                    string reason;
                    it.Category = BomRules.ClassifyCategory(it, out reason);
                    it.CategoryReason = reason;
                }
            }
            return matched;
        }

        public static BomSourceMemory Load(string storePath, string sourcePath) {
            string key = NormalizeKey(sourcePath);
            if (string.IsNullOrEmpty(storePath) || key.Length == 0) return null;
            lock (sync) {
                var all = ReadAllLocked(storePath);
                BomSourceMemory mem;
                return all.TryGetValue(key, out mem) ? mem : null;
            }
        }

        public static void Save(string storePath, BomSourceMemory entry) {
            if (string.IsNullOrEmpty(storePath) || entry == null || string.IsNullOrEmpty(entry.SourceKey)) return;
            lock (sync) {
                var all = ReadAllLocked(storePath);
                if (SettingsFile.IsUnreadable(storePath)) return;
                entry.SourceKey = NormalizeKey(entry.SourceKey);
                if (entry.UpdatedUtcTicks <= 0) entry.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
                all[entry.SourceKey] = entry;

                var kept = all.Values
                    .OrderByDescending(x => x.UpdatedUtcTicks)
                    .Take(MaxEntries)
                    .ToList();

                var tsvRows = new List<string[]>();
                for (int i = 0; i < kept.Count; i++) {
                    var h = kept[i];
                    tsvRows.Add(new[] {
                        "H",
                        h.SourceKey ?? "",
                        h.UpdatedUtcTicks.ToString(CultureInfo.InvariantCulture),
                        h.Customer ?? "",
                        h.ProjectCode ?? "",
                        h.ProjectName ?? "",
                        h.LineNo ?? "",
                        h.StationNo ?? "",
                        h.SequenceNo ?? "",
                        h.MechanismNo ?? "",
                        h.ListTitle ?? "",
                        h.EngineerRegion ?? "",
                        h.EngineerName ?? "",
                        h.IssueDate ?? "",
                        h.IssueDateCustom ? "1" : "0",
                        h.DeliveryDate ?? "",
                        h.OutputBaseDir ?? "",
                        h.OutputFolder ?? "",
                        h.OutputManuallyEdited ? "1" : "0"
                    });
                    foreach (var rm in h.Rows.Values) {
                        tsvRows.Add(new[] {
                            "R",
                            h.SourceKey ?? "",
                            rm.ModelPath ?? "",
                            rm.Selected ? "1" : "0",
                            rm.IncludeInCodeRequest ? "1" : "0",
                            rm.Category.ToString(CultureInfo.InvariantCulture),
                            rm.CategoryManual ? "1" : "0",
                            rm.Material ?? "",
                            rm.MaterialOverridden ? "1" : "0",
                            rm.CadMaterial ?? "",
                            rm.Quantity.ToString(CultureInfo.InvariantCulture),
                            rm.QuantityBlank ? "1" : "0",
                            rm.QuantityOverridden ? "1" : "0",
                            rm.CadOccCount.ToString(CultureInfo.InvariantCulture),
                            rm.ChangeReason ?? "",
                            rm.ChangeReasonOverridden ? "1" : "0",
                            rm.CadChangeReason ?? "",
                            rm.Remark ?? "",
                            rm.RemarkOverridden ? "1" : "0",
                            rm.CadRemark ?? "",
                            rm.Code ?? "",
                            rm.CodeOverridden ? "1" : "0",
                            rm.CadCode ?? "",
                            rm.LookupDrawingNo ?? "",
                            rm.LookupPartName ?? "",
                            rm.TagCode ?? ""
                        });
                    }
                }

                try {
                    SettingsFile.Write(storePath, tsvRows,
                        "天工工具箱 · 出图清单工作台记忆（按装配体/文件夹保存表头、输出位置与零件勾选状态，最多保留 60 组）。删掉本文件恢复默认。");
                } catch (Exception e) {
                    Log.Write("BomMemorySave", e.Message);
                }
            }
        }

        static Dictionary<string, BomSourceMemory> ReadAllLocked(string storePath) {
            var map = new Dictionary<string, BomSourceMemory>(StringComparer.OrdinalIgnoreCase);
            List<string[]> rows;
            try { rows = SettingsFile.Read(storePath); }
            catch (Exception e) { Log.Write("BomMemoryLoad", e.Message); return map; }

            for (int i = 0; i < rows.Count; i++) {
                var r = rows[i];
                if (r == null || r.Length < 3) continue;
                string kind = r[0];
                string sk = NormalizeKey(r[1]);
                if (sk.Length == 0) continue;

                if (string.Equals(kind, "H", StringComparison.Ordinal)) {
                    var m = new BomSourceMemory {
                        SourceKey = sk,
                        UpdatedUtcTicks = ParseLong(Cell(r, 2), 0),
                        Customer = Cell(r, 3),
                        ProjectCode = Cell(r, 4),
                        ProjectName = Cell(r, 5),
                        LineNo = Cell(r, 6),
                        StationNo = Cell(r, 7),
                        SequenceNo = Cell(r, 8),
                        MechanismNo = Cell(r, 9),
                        ListTitle = Cell(r, 10),
                        EngineerRegion = Cell(r, 11),
                        EngineerName = Cell(r, 12),
                        IssueDate = Cell(r, 13),
                        IssueDateCustom = Cell(r, 14) == "1",
                        DeliveryDate = Cell(r, 15),
                        OutputBaseDir = NormalizeKey(Cell(r, 16)),
                        OutputFolder = Cell(r, 17),
                        OutputManuallyEdited = Cell(r, 18) == "1"
                    };
                    map[sk] = m;
                } else if (string.Equals(kind, "R", StringComparison.Ordinal)) {
                    BomSourceMemory owner;
                    if (!map.TryGetValue(sk, out owner)) continue;
                    string mk = NormalizeKey(Cell(r, 2));
                    if (mk.Length == 0) continue;
                    var rm = new BomRowMemory {
                        ModelPath = mk,
                        Selected = Cell(r, 3) != "0",
                        IncludeInCodeRequest = Cell(r, 4) != "0",
                        Category = ParseInt(Cell(r, 5), 4),
                        CategoryManual = Cell(r, 6) == "1",
                        Material = Cell(r, 7),
                        MaterialOverridden = Cell(r, 8) == "1",
                        CadMaterial = Cell(r, 9),
                        Quantity = ParseInt(Cell(r, 10), 1),
                        QuantityBlank = Cell(r, 11) == "1",
                        QuantityOverridden = Cell(r, 12) == "1",
                        CadOccCount = ParseInt(Cell(r, 13), 1),
                        ChangeReason = Cell(r, 14),
                        ChangeReasonOverridden = Cell(r, 15) == "1",
                        CadChangeReason = Cell(r, 16),
                        Remark = Cell(r, 17),
                        RemarkOverridden = Cell(r, 18) == "1",
                        CadRemark = Cell(r, 19),
                        Code = Cell(r, 20),
                        CodeOverridden = Cell(r, 21) == "1",
                        CadCode = Cell(r, 22),
                        LookupDrawingNo = Cell(r, 23),
                        LookupPartName = Cell(r, 24),
                        TagCode = Cell(r, 25)
                    };
                    owner.Rows[mk] = rm;
                }
            }
            return map;
        }

        static string Cell(string[] r, int idx) {
            return idx >= 0 && idx < r.Length && r[idx] != null ? r[idx] : "";
        }

        static int ParseInt(string s, int fallback) {
            int n;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        static long ParseLong(string s, long fallback) {
            long n;
            return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        static bool TryParseIsoDate(string s, out DateTime dt) {
            return DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
        }
    }
}
