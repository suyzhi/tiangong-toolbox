using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TianGongCadSuite {
    public sealed class LineupSyncImportResult {
        public bool WasEmptyProject;
        public int AddedCount;
        public int UpdatedCount;
        public int RemovedCount;
        public int Preserved3DCount;
        public int PreservedCadPointsCount;
        public int ImportedLogsCount;
        public bool CapturedBaseline;
    }

    public sealed class LineupCadDupOccurrence {
        public int PageIndex;
        public string PageId = "";
        public string PageName = "";
        public string PointId = "";
        public string Number = "";
        public bool IsLocated;
        public int Pixels;
        public string Method = "";
    }

    public sealed class LineupCadDupGroup {
        public string Number = "";
        public string DisplayLabel = "";
        public int RecommendedKeepPageIndex;
        public List<LineupCadDupOccurrence> Occurrences = new List<LineupCadDupOccurrence>();
    }

    public sealed class LineupBomSheetRef {
        public string SheetName = "LineUP第二版_BOM";
        public int NumCol1 = 1;  // 1-based Excel column of SK编号 (A=1)
        public int AddrCol1 = 2; // 1-based Excel column of 地址 (B=2, 0=absent)
        public int DescCol1 = 4; // 1-based Excel column of 描述 (D=4, 0=absent)
        public Dictionary<string, int> RowByNumber = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class LineupMechanismStat {
        public string Name = "";
        public int TotalCount;
        public int BoundCount;
        public int PrimaryTotalCount;
        public int PrimaryBoundCount;
    }

    public sealed class LineupScanStub {
        public string ReferenceKey = "";
        public string SourceFile = "";
        public string[] InstancePath = new string[0];
        public string Category = "";
        public string Model = "";
        public string Description = "";
        public string Mechanism = "";
        public string DisplayPath = "";
    }

    public sealed class LineupAutoMatchSuggestion {
        public LineupRecord Record;
        public LineupScanStub Candidate;
        public bool DefaultChecked;
        public string Reason = "";
    }

    // Lineup 增强工作流纯逻辑层（零 WinForms / COM 依赖，供纯逻辑单测与插件界面共用）：
    //   1. 重导本地/加密 Excel 自动按编号同步（更新名称/型号并保留 3D 绑定与位置图箭头）；
    //   2. 全流程统一「编号 · 描述 · 型号（磁开附所属气缸描述与型号）」展示格式化；
    //   3. 跨页编号重复检测、交互去重与对比原表旧页静默剔重；
    //   4. 嵌入原表「LineUP第三版_CAD」的动态 BOM 公式生成（适配真实 BOM 页签名与列位）。
    public static class LineupWorkflowOps {
        static readonly HashSet<string> BomCategories = new HashSet<string>(LineupTableData.Categories);
        static readonly Regex SensorBaseRegex = new Regex(@"^(.+?)([HWM][0-9]*)$", RegexOptions.IgnoreCase);
        static readonly HashSet<string> CadHeaderTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "SK编号", "SK编号No.", "编号", "名称/描述", "IO点位", "插图区域", "项目编号", "工位号", "线体号", "名称", "地址", "0"
        };

        // 判断 CAD 位置图 C/J 列中的单元格内容是否为真实已标 SK 编号（排除模板表头、公式、占位符及 V3.0 示例行）
        public static bool IsExistingCalloutNumber(string raw) {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim();
            if (s.Length == 0 || CadHeaderTokens.Contains(s)) return false;
            if (s.StartsWith("=", StringComparison.Ordinal)) return false;
            if (LineupXlsxReader.IsPlaceholderNumber(s)) return false;
            // 过滤公司 V3.0 模板中的示例表头（如 "Y1C*/Y1C*H/*W/SE/E\n电气元件编号"），防止空白模板被误判为已有标注页
            if (s.IndexOf('*') >= 0) return false;
            if (s.IndexOf("元件编号", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("SK编号", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("插图区域", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("名称/描述", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("IO点位", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return true;
        }

        // 将共用同一 3D 模型（如同阀岛多片电磁阀、或组合总成）而投影到几乎重合坐标的多个点自动纵向微错开，
        // 避免多条红色箭头叠在同一个像素点上看不清。
        public static void FanOutCoincidentPoints(IList<LineupLocationPoint> points) {
            if (points == null || points.Count < 2) return;
            var visited = new bool[points.Count];
            for (int i = 0; i < points.Count; i++) {
                if (visited[i]) continue;
                var pi = points[i];
                if (pi == null || pi.State != "ok") continue;
                var group = new List<int> { i };
                for (int j = i + 1; j < points.Count; j++) {
                    if (visited[j]) continue;
                    var pj = points[j];
                    if (pj == null || pj.State != "ok") continue;
                    double ddx = pj.X - pi.X, ddy = pj.Y - pi.Y;
                    if (ddx * ddx + ddy * ddy <= 0.004 * 0.004) {
                        group.Add(j);
                        visited[j] = true;
                    }
                }
                if (group.Count < 2) continue;
                visited[i] = true;
                double baseY = pi.Y;
                double step = group.Count <= 6 ? 0.013 : Math.Max(0.007, 0.08 / group.Count);
                double half = (group.Count - 1) * 0.5;
                for (int k = 0; k < group.Count; k++) {
                    var pt = points[group[k]];
                    double ny = baseY + (k - half) * step;
                    pt.Y = Math.Max(0.006, Math.Min(0.994, ny));
                }
            }
        }

        // ==================== 1. 重导自动同步 ====================
        public static LineupSyncImportResult SyncImport(LineupProject target, LineupImport batch, string sourceWorkbookPath) {
            if (target == null) throw new ArgumentNullException("target");
            if (batch == null) throw new ArgumentNullException("batch");
            if (target.Records == null) target.Records = new List<LineupRecord>();
            if (target.Sections == null) target.Sections = new List<LineupSection>();
            if (target.Islands == null) target.Islands = new List<LineupIsland>();
            if (target.CadPages == null) target.CadPages = new List<LineupCadPage>();
            if (target.ChangeLogs == null) target.ChangeLogs = new List<LineupChangeLog>();

            var res = new LineupSyncImportResult();
            bool wasEmpty = target.Records.Count == 0;
            res.WasEmptyProject = wasEmpty;

            if (!string.IsNullOrWhiteSpace(sourceWorkbookPath)) {
                try { target.SourceWorkbookPath = Path.GetFullPath(sourceWorkbookPath.Trim()); }
                catch { target.SourceWorkbookPath = sourceWorkbookPath.Trim(); }
            }

            // 收集已有 BOM 记录（按编号索引）与已有阀岛辅助记录（保留阀岛本体的 3D 绑定）
            var oldBomByNum = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
            var oldBomIds = new HashSet<string>(StringComparer.Ordinal);
            var islandAuxRecords = new List<LineupRecord>();
            foreach (var r in target.Records) {
                if (r == null) continue;
                string cat = LineupTableData.Category(r.Category);
                if (BomCategories.Contains(cat)) {
                    oldBomIds.Add(r.Id);
                    string num = (r.Number ?? "").Trim();
                    if (num.Length > 0 && !oldBomByNum.ContainsKey(num)) oldBomByNum[num] = r;
                } else if (r.Category == "阀岛") {
                    islandAuxRecords.Add(r);
                }
            }

            var syncedRecords = new List<LineupRecord>();
            var survivedIds = new HashSet<string>(StringComparer.Ordinal);
            var syncedByNum = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
            var activeIslandKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in batch.Records) {
                if (raw == null) continue;
                var imp = raw.Copy();
                imp.Category = LineupTableData.Category(imp.Category);
                string num = (imp.Number ?? "").Trim();
                LineupRecord old = null;
                if (num.Length > 0 && oldBomByNum.TryGetValue(num, out old)) {
                    // 保留原记录 Id 与全部三维模型绑定，业务字段全部以最新 Excel 为准
                    imp.Id = old.Id;
                    imp.ReferenceKey = old.ReferenceKey ?? "";
                    imp.SourceFile = old.SourceFile ?? "";
                    imp.InstancePath = old.InstancePath == null ? new string[0] : (string[])old.InstancePath.Clone();
                    imp.IslandId = "";
                    imp.ValveId = "";
                    imp.CylinderId = "";
                    imp.Position = "";
                    res.UpdatedCount++;
                    if (!string.IsNullOrEmpty(imp.ReferenceKey)) res.Preserved3DCount++;
                } else {
                    if (string.IsNullOrEmpty(imp.Id)) imp.Id = Guid.NewGuid().ToString("N");
                    res.AddedCount++;
                }
                survivedIds.Add(imp.Id);
                if (num.Length > 0 && !syncedByNum.ContainsKey(num)) syncedByNum[num] = imp;
                string ik = LineupNumbering.IslandKey(num);
                if (ik.Length > 0) activeIslandKeys.Add(ik);
                syncedRecords.Add(imp);
            }

            var removedIds = new HashSet<string>(oldBomIds, StringComparer.Ordinal);
            removedIds.ExceptWith(survivedIds);
            res.RemovedCount = removedIds.Count;

            // 保留仍然有效的阀岛 3D 绑定辅助记录
            if (batch.Islands != null) {
                foreach (var isl in batch.Islands) {
                    if (isl != null && !string.IsNullOrWhiteSpace(isl.Key)) activeIslandKeys.Add(isl.Key.Trim());
                }
            }
            foreach (var aux in islandAuxRecords) {
                string key = (aux.Number ?? "").Trim();
                if (key.Length > 0 && activeIslandKeys.Contains(key)) {
                    syncedRecords.Add(aux);
                    survivedIds.Add(aux.Id);
                }
            }

            target.Records = syncedRecords;

            // 更新分区标题与阀岛配置（以新表为准，若新表未标明阀岛型号则沿用已有配置）
            foreach (var section in batch.Sections) {
                target.Sections.RemoveAll(s => s.Category == section.Category);
                target.Sections.Add(section);
            }
            var oldIslandsByKey = new Dictionary<string, LineupIsland>(StringComparer.OrdinalIgnoreCase);
            foreach (var oi in target.Islands) {
                if (oi != null && !string.IsNullOrWhiteSpace(oi.Key) && !oldIslandsByKey.ContainsKey(oi.Key.Trim()))
                    oldIslandsByKey[oi.Key.Trim()] = oi;
            }
            var nextIslands = new List<LineupIsland>();
            var addedIslandKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (batch.Islands != null) {
                foreach (var isl in batch.Islands) {
                    if (isl == null || string.IsNullOrWhiteSpace(isl.Key)) continue;
                    string k = isl.Key.Trim();
                    if (!addedIslandKeys.Add(k)) continue;
                    var copy = isl.Copy();
                    LineupIsland prevIsl;
                    if (string.IsNullOrWhiteSpace(copy.Model) && oldIslandsByKey.TryGetValue(k, out prevIsl) && !string.IsNullOrWhiteSpace(prevIsl.Model)) {
                        copy.Model = prevIsl.Model;
                        if (string.IsNullOrWhiteSpace(copy.Kind)) copy.Kind = prevIsl.Kind;
                    }
                    nextIslands.Add(copy);
                }
            }
            foreach (var k in activeIslandKeys) {
                LineupIsland prevIsl;
                if (addedIslandKeys.Add(k) && oldIslandsByKey.TryGetValue(k, out prevIsl)) {
                    nextIslands.Add(prevIsl.Copy());
                }
            }
            target.Islands = nextIslands;

            // 同步抬头元数据（新表非空则刷新）
            if (!string.IsNullOrWhiteSpace(batch.ProjectCode)) target.ProjectCode = batch.ProjectCode.Trim();
            if (!string.IsNullOrWhiteSpace(batch.StationCode)) target.StationCode = batch.StationCode.Trim();
            if (!string.IsNullOrWhiteSpace(batch.LineCode)) target.LineCode = batch.LineCode.Trim();

            // 合并更新日志（去重）
            if (batch.ChangeLogs != null && batch.ChangeLogs.Count > 0) {
                foreach (var lg in batch.ChangeLogs) {
                    bool dup = target.ChangeLogs.Any(x =>
                        string.Equals((x.Version ?? "").Trim(), (lg.Version ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                        && string.Equals((x.Date ?? "").Trim(), (lg.Date ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                        && string.Equals((x.Content ?? "").Trim(), (lg.Content ?? "").Trim(), StringComparison.Ordinal));
                    if (!dup) { target.ChangeLogs.Add(lg.Copy()); res.ImportedLogsCount++; }
                }
            }
            if (!string.IsNullOrWhiteSpace(batch.LatestRevision)) target.Revision = batch.LatestRevision.Trim();
            if (string.IsNullOrWhiteSpace(target.Designer) && !string.IsNullOrWhiteSpace(batch.LatestDesigner)) target.Designer = batch.LatestDesigner.Trim();
            if (string.IsNullOrWhiteSpace(target.Editor) && !string.IsNullOrWhiteSpace(batch.LatestEditor)) target.Editor = batch.LatestEditor.Trim();

            // 重建 阀岛 -> 阀片 -> 气缸 -> 气缸传感器 关联
            LineupTableData.InferHierarchy(target);

            // 同步 CAD 位置图页：保留所有存活编号的箭头落点并刷新描述/型号，移除 Excel 已删项
            var syncedById = new Dictionary<string, LineupRecord>(StringComparer.Ordinal);
            foreach (var r in target.Records) {
                if (!string.IsNullOrEmpty(r.Id) && !syncedById.ContainsKey(r.Id)) syncedById[r.Id] = r;
            }
            foreach (var pg in target.CadPages) {
                if (pg == null || pg.Points == null) continue;
                var kept = new List<LineupLocationPoint>(pg.Points.Count);
                foreach (var pt in pg.Points) {
                    if (pt == null) continue;
                    LineupRecord rec = null;
                    if (!string.IsNullOrEmpty(pt.Id)) syncedById.TryGetValue(pt.Id, out rec);
                    if (rec == null && !string.IsNullOrWhiteSpace(pt.Number)) syncedByNum.TryGetValue(pt.Number.Trim(), out rec);
                    if (rec != null) {
                        pt.Id = rec.Id;
                        pt.Number = rec.Number ?? "";
                        pt.Description = rec.Description ?? "";
                        pt.Model = rec.Model ?? "";
                        pt.Category = rec.Category ?? "";
                        kept.Add(pt);
                        res.PreservedCadPointsCount++;
                    } else if (!removedIds.Contains(pt.Id ?? "")) {
                        // 仅当是纯手工孤立点且不在已删旧 BOM 集合中时，同样随整表同步移除；避免残留已删器件的幽灵箭头
                        // 若该点编号在已删旧表里，直接移除
                    }
                }
                pg.Points = kept;
            }

            // 首次导入或尚无基准时记录基准快照
            if ((wasEmpty || target.Baseline == null || target.Baseline.Records == null || target.Baseline.Records.Count == 0) && batch.Records.Count > 0) {
                target.Baseline = LineupRevision.CaptureSnapshot(target, LineupRevision.CurrentVersion(target));
                target.LatestExported = target.Baseline.Copy();
                res.CapturedBaseline = true;
            }

            return res;
        }

        // ==================== 2. 全流程编号辅助识别格式化 ====================
        public static LineupRecord ResolveParentCylinder(LineupProject p, LineupRecord sensor) {
            if (p == null || p.Records == null || sensor == null) return null;
            if (LineupTableData.Category(sensor.Category) != "气缸传感器") return null;
            if (!string.IsNullOrEmpty(sensor.CylinderId)) {
                var direct = p.Records.FirstOrDefault(r => r != null && r.Id == sensor.CylinderId && LineupTableData.Category(r.Category) == "气缸");
                if (direct != null) return direct;
            }
            string num = (sensor.Number ?? "").Trim();
            if (num.Length > 0) {
                var m = SensorBaseRegex.Match(num);
                if (m.Success) {
                    string baseCyl = m.Groups[1].Value.Trim();
                    var byNum = p.Records.FirstOrDefault(r => r != null && LineupTableData.Category(r.Category) == "气缸"
                        && string.Equals((r.Number ?? "").Trim(), baseCyl, StringComparison.OrdinalIgnoreCase));
                    if (byNum != null) return byNum;
                    string trimmedCyl = baseCyl.TrimEnd('-', '_').Trim();
                    if (trimmedCyl.Length > 0 && trimmedCyl != baseCyl) {
                        var byTrim = p.Records.FirstOrDefault(r => r != null && LineupTableData.Category(r.Category) == "气缸"
                            && string.Equals((r.Number ?? "").Trim(), trimmedCyl, StringComparison.OrdinalIgnoreCase));
                        if (byTrim != null) return byTrim;
                    }
                }
            }
            return null;
        }

        public static string FormatCylinderWithMeta(LineupRecord cyl) {
            if (cyl == null) return "";
            var parts = new List<string>(3);
            string num = (cyl.Number ?? "").Trim();
            string desc = (cyl.Description ?? "").Trim();
            string model = (cyl.Model ?? "").Trim();
            if (num.Length > 0) parts.Add(num);
            if (desc.Length > 0) parts.Add(desc);
            if (model.Length > 0) parts.Add(model);
            return string.Join(" · ", parts.ToArray());
        }

        // BOM 总表「所属上级」列：在保留编号的基础上追加上级气缸/阀片的名称与型号，便于一眼识别
        public static string FormatParentDisplay(LineupProject p, LineupRecord r) {
            if (p == null || r == null) return "";
            string cat = LineupTableData.Category(r.Category);
            if (cat == "气缸传感器") {
                var cyl = ResolveParentCylinder(p, r);
                if (cyl != null) return FormatCylinderWithMeta(cyl);
            } else if (cat == "气缸") {
                LineupRecord valve = null;
                if (!string.IsNullOrEmpty(r.ValveId))
                    valve = p.Records.FirstOrDefault(x => x != null && x.Id == r.ValveId);
                if (valve == null) {
                    string vn = LineupNumbering.ValveNumberForCylinder(r.Number);
                    if (vn.Length > 0)
                        valve = p.Records.FirstOrDefault(x => x != null && LineupTableData.Category(x.Category) == "阀片" && string.Equals((x.Number ?? "").Trim(), vn, StringComparison.OrdinalIgnoreCase));
                }
                if (valve != null) {
                    var parts = new List<string>(3);
                    string vn = (valve.Number ?? "").Trim();
                    string vd = (valve.Description ?? "").Trim();
                    string vm = (valve.Model ?? "").Trim();
                    if (vn.Length > 0) parts.Add(vn);
                    if (vd.Length > 0) parts.Add(vd);
                    else if (vm.Length > 0) parts.Add(vm);
                    return string.Join(" · ", parts.ToArray());
                }
            } else if (cat == "阀片") {
                string key = LineupNumbering.IslandKey(r.Number);
                if (key.Length > 0) {
                    string model = LineupNumbering.IslandModel(p, r);
                    return string.IsNullOrWhiteSpace(model) ? key : (key + " · " + model.Trim());
                }
            }
            return LineupHierarchy.Parent(p, r);
        }

        // 统一单行标签：编号 · 描述 · 型号；若是气缸传感器则额外带出所属气缸的描述与型号
        public static string FormatRecordLabel(LineupProject p, LineupRecord r, bool includeNumber = true) {
            if (r == null) return "";
            string num = string.IsNullOrWhiteSpace(r.Number) ? "(未编号)" : r.Number.Trim();
            string desc = (r.Description ?? "").Trim();
            string model = (r.Model ?? "").Trim();
            string cat = LineupTableData.Category(r.Category);

            var parts = new List<string>(4);
            if (includeNumber) parts.Add(num);

            if (cat == "气缸传感器") {
                var cyl = ResolveParentCylinder(p, r);
                if (desc.Length > 0) parts.Add(desc);
                if (cyl != null) {
                    string cylDesc = (cyl.Description ?? "").Trim();
                    string cylModel = (cyl.Model ?? "").Trim();
                    bool descAlreadyHasCyl = cylDesc.Length > 0 && desc.IndexOf(cylDesc, StringComparison.OrdinalIgnoreCase) >= 0;
                    var cylInfo = new List<string>(2);
                    if (cylDesc.Length > 0 && !descAlreadyHasCyl) cylInfo.Add(cylDesc);
                    if (cylModel.Length > 0) cylInfo.Add(cylModel);
                    if (cylInfo.Count > 0) {
                        parts.Add("气缸：" + string.Join(" / ", cylInfo.ToArray()));
                    } else if (!string.IsNullOrWhiteSpace(cyl.Number) && !includeNumber) {
                        parts.Add("气缸：" + cyl.Number.Trim());
                    }
                } else if (model.Length > 0) {
                    parts.Add(model);
                }
                if (parts.Count == (includeNumber ? 1 : 0) && model.Length > 0) parts.Add(model);
            } else {
                if (desc.Length > 0) parts.Add(desc);
                if (model.Length > 0) parts.Add(model);
            }
            return string.Join(" · ", parts.ToArray());
        }

        // CAD 位置图右侧列表第二行摘要（不含编号，第一行已显示编号）
        public static string FormatPointSecondary(LineupProject p, LineupRecord rec, LineupLocationPoint pt) {
            if (rec != null) {
                string meta = FormatRecordLabel(p, rec, false);
                if (meta.Length > 0) return meta;
            }
            if (pt != null) {
                var parts = new List<string>(2);
                string desc = (pt.Description ?? "").Trim();
                string model = (pt.Model ?? "").Trim();
                if (desc.Length > 0) parts.Add(desc);
                if (model.Length > 0) parts.Add(model);
                if (parts.Count > 0) return string.Join(" · ", parts.ToArray());
            }
            return (pt != null && pt.State == "ok") ? "已定位" : "点左图设置箭头";
        }

        // CAD 位置图顶部提示条 / 工具提示完整标签（编号 + 描述 + 型号 + 所属气缸）
        public static string FormatPointFullLabel(LineupProject p, LineupRecord rec, LineupLocationPoint pt) {
            if (rec != null) return FormatRecordLabel(p, rec, true);
            if (pt == null) return "";
            var parts = new List<string>(3);
            string num = (pt.Number ?? "").Trim();
            string desc = (pt.Description ?? "").Trim();
            string model = (pt.Model ?? "").Trim();
            if (num.Length > 0) parts.Add(num);
            if (desc.Length > 0) parts.Add(desc);
            if (model.Length > 0) parts.Add(model);
            return string.Join(" · ", parts.ToArray());
        }

        // ==================== 3. 跨页编号去重 ====================
        static Dictionary<string, LineupRecord> IndexRecordsById(LineupProject p) {
            var map = new Dictionary<string, LineupRecord>(StringComparer.Ordinal);
            if (p != null && p.Records != null) {
                foreach (var r in p.Records)
                    if (r != null && !string.IsNullOrEmpty(r.Id) && !map.ContainsKey(r.Id)) map[r.Id] = r;
            }
            return map;
        }

        static Dictionary<string, LineupRecord> IndexRecordsByNum(LineupProject p) {
            var map = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
            if (p != null && p.Records != null) {
                foreach (var r in p.Records) {
                    if (r == null) continue;
                    string n = (r.Number ?? "").Trim();
                    if (n.Length > 0 && !map.ContainsKey(n)) map[n] = r;
                }
            }
            return map;
        }

        public static string ResolvePointNumber(LineupLocationPoint pt, IDictionary<string, LineupRecord> byId) {
            if (pt == null) return "";
            LineupRecord rec;
            if (byId != null && !string.IsNullOrEmpty(pt.Id) && byId.TryGetValue(pt.Id, out rec) && !string.IsNullOrWhiteSpace(rec.Number)) {
                return rec.Number.Trim();
            }
            return (pt.Number ?? "").Trim();
        }

        // 查找在指定图页范围（默认全部页）中出现超过 1 次的编号，并给出推荐保留页：
        // 规则：优先淘汰未定位项；若多页均已定位，默认保留后建的局部图（较大 PageIndex）。
        public static List<LineupCadDupGroup> FindCrossPageDuplicates(LineupProject p, IList<int> pageIndices = null) {
            var groups = new List<LineupCadDupGroup>();
            if (p == null || p.CadPages == null || p.CadPages.Count == 0) return groups;

            var byId = IndexRecordsById(p);
            var byNum = IndexRecordsByNum(p);
            var indices = pageIndices != null
                ? pageIndices.Where(i => i >= 0 && i < p.CadPages.Count).Distinct().OrderBy(i => i).ToList()
                : Enumerable.Range(0, p.CadPages.Count).ToList();

            var occByNum = new Dictionary<string, List<LineupCadDupOccurrence>>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (int pi in indices) {
                var pg = p.CadPages[pi];
                if (pg == null || pg.Points == null) continue;
                string pgName = string.IsNullOrWhiteSpace(pg.Name) ? ("图页" + (pi + 1)) : pg.Name.Trim();
                foreach (var pt in pg.Points) {
                    string num = ResolvePointNumber(pt, byId);
                    if (num.Length == 0) continue;
                    List<LineupCadDupOccurrence> list;
                    if (!occByNum.TryGetValue(num, out list)) {
                        list = new List<LineupCadDupOccurrence>();
                        occByNum[num] = list;
                        order.Add(num);
                    }
                    list.Add(new LineupCadDupOccurrence {
                        PageIndex = pi,
                        PageId = pg.Id ?? "",
                        PageName = pgName,
                        PointId = pt.Id ?? "",
                        Number = num,
                        IsLocated = pt.State == "ok",
                        Pixels = pt.Pixels,
                        Method = pt.Method ?? ""
                    });
                }
            }

            foreach (string num in order) {
                var list = occByNum[num];
                // 跨页重复或同页多标均纳入去重清单
                if (list.Count < 2) continue;

                // 优先保留已定位的最后一张（后建的局部放大图）；若均未定位则保留最后一张
                var located = list.Where(o => o.IsLocated).ToList();
                int keepPage = located.Count > 0 ? located.Last().PageIndex : list.Last().PageIndex;

                LineupRecord rec = null;
                if (!byNum.TryGetValue(num, out rec)) {
                    var firstWithId = list.FirstOrDefault(o => !string.IsNullOrEmpty(o.PointId) && byId.ContainsKey(o.PointId));
                    if (firstWithId != null) rec = byId[firstWithId.PointId];
                }
                string label = rec != null ? FormatRecordLabel(p, rec, true) : num;

                // 若同页内出现多条同号，按页合并展示选项（同一页取优者作为代表）
                var perPage = new List<LineupCadDupOccurrence>();
                foreach (var g in list.GroupBy(o => o.PageIndex).OrderBy(g => g.Key)) {
                    var best = g.OrderByDescending(o => o.IsLocated ? 1 : 0).ThenByDescending(o => o.Pixels).First();
                    perPage.Add(best);
                }

                groups.Add(new LineupCadDupGroup {
                    Number = num,
                    DisplayLabel = label,
                    RecommendedKeepPageIndex = keepPage,
                    Occurrences = perPage
                });
            }
            return groups;
        }

        // 按「编号 -> 保留页下标」应用去重（删除其余页的同编号点，并在保留页也顺便清理同页内多余重复点）
        public static int ApplyDeduplication(LineupProject p, IDictionary<string, int> keepPageIndexByNumber, IList<int> scopePageIndices = null) {
            if (p == null || p.CadPages == null || keepPageIndexByNumber == null || keepPageIndexByNumber.Count == 0) return 0;
            var byId = IndexRecordsById(p);
            var scope = scopePageIndices != null
                ? new HashSet<int>(scopePageIndices.Where(i => i >= 0 && i < p.CadPages.Count))
                : new HashSet<int>(Enumerable.Range(0, p.CadPages.Count));

            int removed = 0;
            foreach (int pi in scope.OrderBy(i => i)) {
                var pg = p.CadPages[pi];
                if (pg == null || pg.Points == null || pg.Points.Count == 0) continue;

                // 先在保留页挑出每个重复编号的最佳单点（优先已定位）
                var bestIdxInPage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < pg.Points.Count; i++) {
                    string num = ResolvePointNumber(pg.Points[i], byId);
                    int keepPi;
                    if (num.Length == 0 || !keepPageIndexByNumber.TryGetValue(num, out keepPi) || keepPi != pi) continue;
                    int prevIdx;
                    if (!bestIdxInPage.TryGetValue(num, out prevIdx)) {
                        bestIdxInPage[num] = i;
                    } else {
                        bool prevOk = pg.Points[prevIdx].State == "ok";
                        bool curOk = pg.Points[i].State == "ok";
                        if (curOk && !prevOk) bestIdxInPage[num] = i;
                    }
                }

                var kept = new List<LineupLocationPoint>(pg.Points.Count);
                for (int i = 0; i < pg.Points.Count; i++) {
                    var pt = pg.Points[i];
                    string num = ResolvePointNumber(pt, byId);
                    int keepPi;
                    if (num.Length > 0 && keepPageIndexByNumber.TryGetValue(num, out keepPi)) {
                        if (keepPi != pi) {
                            removed++;
                            continue;
                        }
                        int winner;
                        if (bestIdxInPage.TryGetValue(num, out winner) && winner != i) {
                            removed++;
                            continue;
                        }
                    }
                    kept.Add(pt);
                }
                pg.Points = kept;
            }
            return removed;
        }

        // 对比原表「LineUP第三版_CAD」已有编号，静默剔除原表已标过的编号（只保留未标的新编号）
        public static LineupCadPage FilterPageForExistingNumbers(
            LineupCadPage page,
            IDictionary<string, LineupRecord> byId,
            HashSet<string> existingNumbers,
            out List<string> skippedNumbers) {
            skippedNumbers = new List<string>();
            if (page == null) return null;
            var filtered = page.Copy();
            if (existingNumbers == null || existingNumbers.Count == 0 || filtered.Points == null || filtered.Points.Count == 0) {
                return filtered;
            }
            var kept = new List<LineupLocationPoint>(filtered.Points.Count);
            foreach (var pt in filtered.Points) {
                string num = ResolvePointNumber(pt, byId);
                if (num.Length > 0 && existingNumbers.Contains(num)) {
                    skippedNumbers.Add(num);
                    continue;
                }
                kept.Add(pt);
            }
            filtered.Points = kept;
            return filtered;
        }

        // ==================== 4. 嵌入原表动态 BOM 公式构造 ====================
        public static string ColLetters(int col1Based) {
            if (col1Based < 1) return "A";
            string res = "";
            int n = col1Based;
            while (n > 0) {
                n--;
                res = (char)('A' + (n % 26)) + res;
                n /= 26;
            }
            return res;
        }

        public static string EscapeExcelSheetRef(string sheetName) {
            string s = string.IsNullOrEmpty(sheetName) ? "LineUP第二版_BOM" : sheetName;
            return "'" + s.Replace("'", "''") + "'";
        }

        public static string FormatTagSuffix(string tag) {
            if (string.IsNullOrWhiteSpace(tag)) return "";
            string clean = LineupXmlSanitizer.Clean(tag).Replace("\r", " ").Replace("\n", " ").Replace("\"", "").Trim();
            return clean.Length == 0 ? "" : (" [" + clean + "]");
        }

        // 公司标准模板 SK编号单元格公式：='实际BOM页签名'!A行号；原表 BOM 找不到该编号时自动回退纯文本
        public static string BuildCadNumberFormula(LineupBomSheetRef bomRef, string skNumber, out bool isFormula) {
            isFormula = false;
            string num = (skNumber ?? "").Trim();
            if (num.Length == 0) return "";
            int row;
            if (bomRef != null && bomRef.NumCol1 >= 1 && bomRef.RowByNumber != null && bomRef.RowByNumber.TryGetValue(num, out row) && row > 0) {
                isFormula = true;
                return "=" + EscapeExcelSheetRef(bomRef.SheetName) + "!" + ColLetters(bomRef.NumCol1) + row;
            }
            return num;
        }

        // 公司标准模板 名称/描述 与 IO点位 联动公式：自动适配原表真实 BOM 页签名与列号
        public static string BuildCadVlookupFormula(LineupBomSheetRef bomRef, string numCellRef, int targetCol1, string tagSuffix) {
            if (bomRef == null || bomRef.NumCol1 < 1 || targetCol1 < 1 || string.IsNullOrWhiteSpace(numCellRef)) return "";
            string sh = EscapeExcelSheetRef(bomRef.SheetName);
            string tagPart = string.IsNullOrEmpty(tagSuffix) ? "" : ("&\"" + tagSuffix + "\"");
            if (targetCol1 >= bomRef.NumCol1) {
                string startCol = ColLetters(bomRef.NumCol1);
                string endCol = ColLetters(targetCol1);
                int colIdx = targetCol1 - bomRef.NumCol1 + 1;
                return "=IF(" + numCellRef + "=\"\",\"\",IFERROR(VLOOKUP(" + numCellRef + "," + sh + "!$" + startCol + ":$" + endCol + "," + colIdx + ",0)&\"\",\"\")" + tagPart + ")";
            } else {
                // 极端自定义表把地址/描述放在编号列左侧时自动降级用 INDEX/MATCH，绝不报 #VALUE!
                string keyCol = ColLetters(bomRef.NumCol1);
                string valCol = ColLetters(targetCol1);
                return "=IF(" + numCellRef + "=\"\",\"\",IFERROR(INDEX(" + sh + "!$" + valCol + ":$" + valCol + ",MATCH(" + numCellRef + "," + sh + "!$" + keyCol + ":$" + keyCol + ",0))&\"\",\"\")" + tagPart + ")";
            }
        }

        // ==================== 5. 机构分组、可标器件筛选、自动带 H/W、同阀岛共用与智能 3D 型号匹配 ====================
        public static string RecordMechanism(LineupRecord r) {
            if (r == null) return "";
            string m = Regex.Replace((r.Mechanism ?? "").Trim(), @"\s+", " ").Trim();
            if (m.Length > 0) return m;
            return Regex.Replace((r.Notes ?? "").Trim(), @"\s+", " ").Trim();
        }

        // 查找同一阀岛下其余阀片（用于「一键同阀岛全部阀片共用此 3D 阀岛模型」，省去对同一阀岛反复点选）
        public static List<LineupRecord> FindSiblingIslandValves(LineupProject p, LineupRecord valve, bool unboundOnly) {
            var res = new List<LineupRecord>();
            if (p == null || p.Records == null || valve == null) return res;
            if (LineupTableData.Category(valve.Category) != "阀片") return res;
            string key = LineupNumbering.IslandKey(valve.Number);
            if (key.Length == 0) return res;
            foreach (var r in p.Records) {
                if (r == null || r.Id == valve.Id) continue;
                if (LineupTableData.Category(r.Category) != "阀片") continue;
                if (string.IsNullOrWhiteSpace(r.Number)) continue;
                if (unboundOnly && !string.IsNullOrEmpty(r.ReferenceKey)) continue;
                if (string.Equals(LineupNumbering.IslandKey(r.Number), key, StringComparison.OrdinalIgnoreCase)) {
                    res.Add(r);
                }
            }
            return res;
        }

        // 返回与指定记录共用同一 3D 模型 ReferenceKey 的其他记录（如同一阀岛上的多片电磁阀、或一体化组合件）
        public static List<LineupRecord> ListSharedModelPeers(LineupProject p, LineupRecord rec) {
            var res = new List<LineupRecord>();
            if (p == null || p.Records == null || rec == null || string.IsNullOrEmpty(rec.ReferenceKey)) return res;
            foreach (var r in p.Records) {
                if (r == null || r.Id == rec.Id) continue;
                if (string.Equals(r.ReferenceKey, rec.ReferenceKey, StringComparison.Ordinal)) res.Add(r);
            }
            return res;
        }

        // 是否适合在「② 标记 CAD 模型」中作为主器件标记（排除未编号的先导阀/空位预留占位行，且默认把气缸磁开归为可随气缸自动派生）
        public static bool IsMarkableRecord(LineupRecord r, bool includeCylinderSensors) {
            if (r == null) return false;
            string num = (r.Number ?? "").Trim();
            if (num.Length == 0) return false;
            string cat = LineupTableData.Category(r.Category);
            if (!BomCategories.Contains(cat)) return false;
            if (!includeCylinderSensors && cat == "气缸传感器") return false;
            return true;
        }

        public static bool IsPrimaryMarkable(LineupRecord r) {
            return IsMarkableRecord(r, false);
        }

        // 项目感知主器件判定：除标准主器件外，若某条气缸传感器在清单中找不到所属气缸（孤立磁开），
        // 截图时无法从气缸自动继承坐标，故直接纳入主器件提醒用户标记，绝不静默漏标。
        public static bool IsPrimaryMarkable(LineupProject p, LineupRecord r) {
            if (!IsMarkableRecord(r, true)) return false;
            if (LineupTableData.Category(r.Category) != "气缸传感器") return true;
            return p != null && ResolveParentCylinder(p, r) == null;
        }

        public static List<LineupMechanismStat> ListMechanisms(LineupProject p) {
            var order = new List<string>();
            var byName = new Dictionary<string, LineupMechanismStat>(StringComparer.OrdinalIgnoreCase);
            if (p == null || p.Records == null) return new List<LineupMechanismStat>();

            foreach (var r in p.Records) {
                if (!IsMarkableRecord(r, true)) continue;
                string mech = RecordMechanism(r);
                if (mech.Length == 0) mech = "未分机构";
                LineupMechanismStat st;
                if (!byName.TryGetValue(mech, out st)) {
                    st = new LineupMechanismStat { Name = mech };
                    byName[mech] = st;
                    order.Add(mech);
                }
                bool bound = !string.IsNullOrEmpty(r.ReferenceKey);
                st.TotalCount++;
                if (bound) st.BoundCount++;
                if (IsPrimaryMarkable(p, r)) {
                    st.PrimaryTotalCount++;
                    if (bound) st.PrimaryBoundCount++;
                }
            }
            var res = new List<LineupMechanismStat>(order.Count);
            foreach (var k in order) res.Add(byName[k]);
            return res;
        }

        // 给定已选 BOM 记录 ID 集合，在保持原顺序的基础上，自动把所选气缸名下的 H/W/M 磁开传感器一并带出
        public static List<string> ExpandWithChildSensors(LineupProject p, IEnumerable<string> selectedIds) {
            var res = new List<string>();
            if (p == null || p.Records == null || selectedIds == null) return res;
            var sel = new HashSet<string>(selectedIds.Where(x => !string.IsNullOrEmpty(x)), StringComparer.Ordinal);
            if (sel.Count == 0) return res;

            var selectedCylIds = new HashSet<string>(StringComparer.Ordinal);
            var selectedCylNums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in p.Records) {
                if (r == null || !sel.Contains(r.Id)) continue;
                if (LineupTableData.Category(r.Category) == "气缸") {
                    selectedCylIds.Add(r.Id);
                    string cn = (r.Number ?? "").Trim();
                    if (cn.Length > 0) selectedCylNums.Add(cn);
                }
            }

            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in p.Records) {
                if (r == null || string.IsNullOrEmpty(r.Id)) continue;
                bool keep = sel.Contains(r.Id);
                if (!keep && selectedCylIds.Count > 0 && LineupTableData.Category(r.Category) == "气缸传感器") {
                    if (!string.IsNullOrEmpty(r.CylinderId) && selectedCylIds.Contains(r.CylinderId)) {
                        keep = true;
                    } else {
                        var parent = ResolveParentCylinder(p, r);
                        if (parent != null && (selectedCylIds.Contains(parent.Id) || selectedCylNums.Contains((parent.Number ?? "").Trim()))) {
                            keep = true;
                        }
                    }
                }
                if (keep && added.Add(r.Id)) res.Add(r.Id);
            }
            return res;
        }

        static string NormalizeModelToken(string raw) {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++) {
                char ch = raw[i];
                if (char.IsLetterOrDigit(ch)) sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        static bool ModelTokenMatches(string recModel, string candModel) {
            string a = NormalizeModelToken(recModel);
            string b = NormalizeModelToken(candModel);
            if (a.Length < 4 || b.Length < 4) return false;
            if (string.Equals(a, b, StringComparison.Ordinal)) return true;
            if (a.Length >= 6 && b.Contains(a)) return true;
            if (b.Length >= 6 && a.Contains(b)) return true;
            return false;
        }

        // 将扫描到的未绑 3D 器件候选与清单中未绑定的 BOM 记录进行智能匹配建议：
        //   · 严格 1-对-1 无歧义匹配（同型号在清单和 3D 中均唯一，或同机构+同型号均唯一）默认勾选；
        //   · 1-对-多同型号候选默认不勾选并提示原因，绝不静默错绑气缸序号。
        public static List<LineupAutoMatchSuggestion> MatchScannedCandidatesToRecords(LineupProject p, IList<LineupScanStub> scanned) {
            var suggestions = new List<LineupAutoMatchSuggestion>();
            if (p == null || p.Records == null || scanned == null || scanned.Count == 0) return suggestions;

            var usedKeys = new HashSet<string>(
                p.Records.Where(r => r != null && !string.IsNullOrEmpty(r.ReferenceKey)).Select(r => r.ReferenceKey),
                StringComparer.Ordinal);
            var unboundRecs = p.Records.Where(r => IsMarkableRecord(r, true) && string.IsNullOrEmpty(r.ReferenceKey)).ToList();
            var unboundCands = scanned.Where(c => c != null && !string.IsNullOrEmpty(c.ReferenceKey) && !usedKeys.Contains(c.ReferenceKey)).ToList();
            if (unboundRecs.Count == 0 || unboundCands.Count == 0) return suggestions;

            var matchedRecIds = new HashSet<string>(StringComparer.Ordinal);
            var matchedCandKeys = new HashSet<string>(StringComparer.Ordinal);

            // 第 1 轮：机构名 + 型号双重精确唯一匹配
            foreach (var rec in unboundRecs) {
                if (matchedRecIds.Contains(rec.Id)) continue;
                string rMech = RecordMechanism(rec);
                if (rMech.Length == 0 || string.IsNullOrWhiteSpace(rec.Model)) continue;
                string rCat = LineupTableData.Category(rec.Category);
                var sameGroupRecs = unboundRecs.Where(x => !matchedRecIds.Contains(x.Id)
                    && LineupTableData.Category(x.Category) == rCat
                    && string.Equals(RecordMechanism(x), rMech, StringComparison.OrdinalIgnoreCase)
                    && ModelTokenMatches(x.Model, rec.Model)).ToList();
                var sameGroupCands = unboundCands.Where(c => !matchedCandKeys.Contains(c.ReferenceKey)
                    && LineupTableData.Category(c.Category) == rCat
                    && !string.IsNullOrWhiteSpace(c.Mechanism)
                    && (c.Mechanism.IndexOf(rMech, StringComparison.OrdinalIgnoreCase) >= 0 || rMech.IndexOf(c.Mechanism, StringComparison.OrdinalIgnoreCase) >= 0)
                    && ModelTokenMatches(rec.Model, c.Model)).ToList();
                if (sameGroupRecs.Count == 1 && sameGroupCands.Count == 1) {
                    var c = sameGroupCands[0];
                    matchedRecIds.Add(rec.Id);
                    matchedCandKeys.Add(c.ReferenceKey);
                    suggestions.Add(new LineupAutoMatchSuggestion {
                        Record = rec, Candidate = c, DefaultChecked = true,
                        Reason = "唯一匹配（同机构 + 同型号）"
                    });
                }
            }

            // 第 2 轮：全站型号精确唯一匹配（1-对-1 默认勾选；同型号多件给提示但不默认勾选）
            foreach (var rec in unboundRecs) {
                if (matchedRecIds.Contains(rec.Id) || string.IsNullOrWhiteSpace(rec.Model)) continue;
                string rCat = LineupTableData.Category(rec.Category);
                var sameModelRecs = unboundRecs.Where(x => !matchedRecIds.Contains(x.Id)
                    && LineupTableData.Category(x.Category) == rCat
                    && ModelTokenMatches(x.Model, rec.Model)).ToList();
                var sameModelCands = unboundCands.Where(c => !matchedCandKeys.Contains(c.ReferenceKey)
                    && (string.IsNullOrEmpty(c.Category) || LineupTableData.Category(c.Category) == rCat)
                    && ModelTokenMatches(rec.Model, c.Model)).ToList();
                if (sameModelCands.Count == 0) continue;
                if (sameModelRecs.Count == 1 && sameModelCands.Count == 1) {
                    var c = sameModelCands[0];
                    matchedRecIds.Add(rec.Id);
                    matchedCandKeys.Add(c.ReferenceKey);
                    suggestions.Add(new LineupAutoMatchSuggestion {
                        Record = rec, Candidate = c, DefaultChecked = true,
                        Reason = "唯一匹配（同型号）"
                    });
                } else {
                    // 仅提供顺序配对预览（默认不勾选，避免同型号多气缸错号）
                    int pairCnt = Math.Min(sameModelRecs.Count, sameModelCands.Count);
                    for (int i = 0; i < pairCnt; i++) {
                        var rr = sameModelRecs[i];
                        var cc = sameModelCands[i];
                        if (matchedRecIds.Contains(rr.Id) || matchedCandKeys.Contains(cc.ReferenceKey)) continue;
                        matchedRecIds.Add(rr.Id);
                        matchedCandKeys.Add(cc.ReferenceKey);
                        suggestions.Add(new LineupAutoMatchSuggestion {
                            Record = rr, Candidate = cc, DefaultChecked = false,
                            Reason = "同型号多实例（" + sameModelRecs.Count + " 行 / " + sameModelCands.Count + " 件），请核对后勾选"
                        });
                    }
                }
            }
            return suggestions;
        }
    }
}
