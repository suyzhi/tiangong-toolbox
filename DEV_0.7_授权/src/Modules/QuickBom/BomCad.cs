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
using A = SolidEdgeAssembly;
using D = SolidEdgeDraft;
using F = SolidEdgeFramework;
using G = SolidEdgeGeometry;
using P = SolidEdgePart;

namespace TianGongCadSuite {
    // 快速出清单的 CAD 交互层：
    //   1. 从当前装配 / 工程图 / 零件或指定文件夹收集加工件，识别焊接件子装配，配对同名 .dft；
    //   2. 进程内经 SolidEdge.FileProperties 毫秒级读取属性卡（兼容 .asm 的「零件名」「材料」与 .par 的「零件名称」「Material」）；
    //   3. 导出每个零件的 6 种格式：
    //      · 原三维（.par/.psm/.asm）与 .dft 经非白名单进程 SuiteRenameWorker.exe --copy 复制，保持公司透明加密头不解密；
    //      · .step 经三维文档 SaveCopyAs 导出；
    //      · .dwg / .pdf 经工程图 SaveCopyAs 导出；
    //      · .jpg 经工程图 SheetWindow.SaveAsImage 导出（实测 DraftDocument.SaveCopyAs(".jpg") 写出的是 OLE 复合文档而非真 JPEG）。
    //   4. 可选离屏渲染三维等轴测缩略图 PNG（复用 PreviewMesh + MeshView），写进《加工件清单.xlsx》。
    public sealed class BomCad {
        const string IntelligentToolAddInGuid = "{B4EC3F0C-E110-4578-84B5-4DF733BD79D4}";
        readonly F.Application app;
        readonly HashSet<string> hostPropCardFields;
        public readonly List<string> SkippedSubs = new List<string>();

        public BomCad(F.Application application) {
            app = application;
            hostPropCardFields = application != null
                ? new HashSet<string>(PropCardCad.LoadHostPropertyCardFields(), StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        // ---------- 收集 ----------

        public List<BomItem> CollectFromActive(out string source, out string sourcePath, Action<string> pulse) {
            source = "没有打开的文档";
            sourcePath = "";
            SkippedSubs.Clear();
            var items = new List<BomItem>();
            if (app == null) return items;

            object doc = null;
            try { doc = app.ActiveDocument; } catch { }
            if (doc == null) return items;

            string rootFile = SafeFullName(doc);
            sourcePath = rootFile;

            var asm = doc as A.AssemblyDocument;
            if (asm != null) {
                source = "装配「" + Path.GetFileName(rootFile) + "」";
                return CollectAssemblyTree(asm, rootFile, pulse);
            }

            var dft = doc as D.DraftDocument;
            if (dft != null) {
                source = "工程图「" + Path.GetFileName(rootFile) + "」";
                var seenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try {
                    var links = dft.ModelLinks;
                    for (int i = 1; i <= links.Count; i++) {
                        var link = links.Item(i);
                        string mf = ""; try { mf = link.FileName; } catch { }
                        if (string.IsNullOrEmpty(mf)) continue;
                        try { mf = Path.GetFullPath(mf); } catch { }
                        if (!seenLinks.Add(mf)) continue;
                        A.AssemblyDocument subAsm = null;
                        try { subAsm = link.ModelDocument as A.AssemblyDocument; } catch { }
                        string draftForModel = BomRules.PairDraftPath(mf);
                        if (string.IsNullOrEmpty(draftForModel)) draftForModel = rootFile;
                        if (subAsm != null) {
                            // 统一走递归装配树收集：既能逐层展开中文命名子装配里的全部下层加工件，又能准确识别真正的叶级焊接件并关联当前工程图
                            var subItems = CollectAssemblyTree(subAsm, mf, pulse, draftForModel);
                            foreach (var si in subItems) if (seenModels.Add(si.ModelPath)) items.Add(si);
                        } else if (seenModels.Add(mf)) {
                            object mdoc = null; try { mdoc = link.ModelDocument; } catch { }
                            var it = BuildItem(mf, draftForModel, 1, true, "", mdoc);
                            if (mdoc != null) TryReadOpenMetrics(mdoc, it);
                            ApplyAutoCategory(it);
                            items.Add(it);
                        }
                    }
                } catch (Exception e) { Log.Write("BomCollectDraft", e); }
                return items;
            }

            if (BomRules.IsModelExtension(rootFile)) {
                source = "当前模型「" + Path.GetFileName(rootFile) + "」";
                string dftPath = BomRules.PairDraftPath(rootFile);
                var it = BuildItem(rootFile, dftPath, 1, true, "", doc);
                TryReadOpenMetrics(doc, it);
                ApplyAutoCategory(it);
                items.Add(it);
            }
            return items;
        }

        List<BomItem> CollectAssemblyTree(A.AssemblyDocument rootAsm, string rootFile, Action<string> pulse, string rootDraftOverride = "") {
            try { if (!string.IsNullOrEmpty(rootFile)) rootFile = Path.GetFullPath(rootFile); } catch { }
            var order = new List<string>();
            var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var walkedAsms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(rootFile)) walkedAsms.Add(rootFile);
            var childrenOf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var loadedDocs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var occMap = new Dictionary<string, A.Occurrence>(StringComparer.OrdinalIgnoreCase);
            loadedDocs[rootFile] = rootAsm;

            WalkAssembly(rootAsm, rootFile, 0, discovered, walkedAsms, order, childrenOf, loadedDocs, occMap, pulse);
            // 按 DAG 递归累乘父级实例数，保证多实例子装配下层零件数量 = Σ(父级倍率 × 局部实例数)
            var counts = BomRules.ComputeAssemblyCounts(rootFile, childrenOf);

            // 识别叶级焊接件（本身有同名 .dft，且下面没有带公司图号/工程图的独立加工件）
            var topProject = BomRules.ExtractProjectCode(Path.GetFileNameWithoutExtension(rootFile));
            if (topProject.Length == 0) topProject = BomRules.PickTopProject(order);

            var weldmentRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var insideWeldment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in order) {
                if (!f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) continue;
                string dft = BomRules.PairDraftPath(f);
                if (dft.Length == 0 && !BomRules.HasCompanyDrawingNumber(Path.GetFileNameWithoutExtension(f))) continue;
                if (!HasCustomChild(f, childrenOf, new HashSet<string>(StringComparer.OrdinalIgnoreCase))) {
                    weldmentRoots.Add(f);
                    MarkDescendants(f, Path.GetFileNameWithoutExtension(f), childrenOf, insideWeldment, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                }
            }

            var items = new List<BomItem>();
            // 根装配本身：若本身就是焊接件（无独立子加工件且有图号/工程图）则默认勾选；
            // 若是总装配（下面有独立子加工件）也收进表里（默认不勾），方便在三合一工作台里同时改总装配的属性卡或文件名。
            bool rootHasCustomChild = HasCustomChild(rootFile, childrenOf, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            string rootDraft = BomRules.PairDraftPath(rootFile);
            if (rootDraft.Length == 0 && !string.IsNullOrEmpty(rootDraftOverride)) rootDraft = rootDraftOverride;
            bool rootIsWeld = !rootHasCustomChild && (rootDraft.Length > 0 || BomRules.HasCompanyDrawingNumber(Path.GetFileNameWithoutExtension(rootFile)));
            if (rootIsWeld) {
                // 根装配本身就是叶级焊接件时，把其下属无图号子零件也标为属于该焊接件，避免重复勾选
                MarkDescendants(rootFile, Path.GetFileNameWithoutExtension(rootFile), childrenOf, insideWeldment, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrEmpty(rootFile) && File.Exists(rootFile)) {
                var rootItem = BuildItem(rootFile, rootDraft, 1, rootIsWeld, rootIsWeld ? "" : "顶层总装配", rootAsm);
                TryReadOpenMetrics(rootAsm, rootItem);
                ApplyAutoCategory(rootItem);
                items.Add(rootItem);
            }

            for (int i = 0; i < order.Count; i++) {
                string f = order[i];
                if (pulse != null) pulse("读取属性 " + (i + 1) + "/" + order.Count + "：" + Path.GetFileName(f));
                string dft = BomRules.PairDraftPath(f);
                int occCount = counts.ContainsKey(f) ? counts[f] : 1;
                bool selected;
                string skipReason = "";

                if (weldmentRoots.Contains(f)) {
                    selected = true;
                } else if (f.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) {
                    selected = false;
                    skipReason = "父级机构装配";
                } else if (insideWeldment.ContainsKey(f)) {
                    // 焊接件内部的虚拟/无磁盘文件子件（如天工自动生成的角撑板_1..6）不混进表里
                    if (!File.Exists(f)) continue;
                    selected = false;
                    skipReason = "属于焊接件「" + insideWeldment[f] + "」";
                } else {
                    selected = BomRules.IsCustomBomPart(f, topProject, dft.Length > 0, out skipReason);
                }

                object loaded;
                loadedDocs.TryGetValue(f, out loaded);
                A.Occurrence occRef;
                occMap.TryGetValue(f, out occRef);
                Func<object> lazyDoc = occRef != null ? (Func<object>)(() => {
                    try { var oc = occRef; return Attempt("回退读实例文档", () => oc.OccurrenceDocument); } catch { return null; }
                }) : null;
                var item = BuildItem(f, dft, occCount, selected, skipReason, loaded, lazyDoc);
                if (loaded != null) TryReadOpenMetrics(loaded, item);
                ApplyAutoCategory(item);
                items.Add(item);
            }

            // 汇总每个装配体下属结构子件的型材 / 钢焊倾向，防止铝型材框架/支架装配体被误判为焊接件
            var itemByPath = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++) {
                if (!string.IsNullOrEmpty(items[i].ModelPath) && !itemByPath.ContainsKey(items[i].ModelPath)) {
                    itemByPath[items[i].ModelPath] = items[i];
                }
            }
            for (int i = 0; i < items.Count; i++) {
                var it = items[i];
                if (!it.IsAssembly) continue;
                int sc, pc, wc;
                BomRules.SummarizeAssemblyChildren(it.ModelPath, childrenOf, itemByPath, out sc, out pc, out wc);
                it.AssemblyChildCount = sc;
                it.AssemblyProfileChildCount = pc;
                it.AssemblyWeldSteelChildCount = wc;
                ApplyAutoCategory(it);
            }

            // 已勾选的排前面，同组按图号排序
            return items
                .OrderByDescending(x => x.Selected)
                .ThenBy(x => x.DrawingNo, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        void WalkAssembly(A.AssemblyDocument asm, string asmPath, int depth,
            HashSet<string> discovered, HashSet<string> walkedAsms, List<string> order,
            Dictionary<string, List<string>> childrenOf, Dictionary<string, object> loadedDocs,
            Dictionary<string, A.Occurrence> occMap, Action<string> pulse) {
            if (asm == null || depth > 8) return;
            List<string> kids;
            if (!childrenOf.TryGetValue(asmPath, out kids)) { kids = new List<string>(); childrenOf[asmPath] = kids; }

            A.Occurrences occs = null;
            try { occs = Attempt("读装配实例", () => asm.Occurrences); } catch (Exception e) { Log.Write("BomWalkOccs " + asmPath, e); return; }
            int n = 0; try { n = occs.Count; } catch { }
            for (int i = 1; i <= n; i++) {
                A.Occurrence occ = null;
                try { occ = occs.Item(i); } catch { continue; }
                bool hidden = false;
                try { if (!occ.Visible || occ.DisplayAsReference) hidden = true; } catch { }
                if (hidden) continue;

                string f = "";
                try { f = occ.OccurrenceFileName; } catch { }
                if (string.IsNullOrEmpty(f)) continue;
                try { f = Path.GetFullPath(f); } catch { }

                kids.Add(f);
                if (discovered.Add(f)) {
                    order.Add(f);
                    if (!occMap.ContainsKey(f)) occMap[f] = occ;
                }

                bool sub = false;
                try { sub = occ.Subassembly; } catch { }
                if (sub && walkedAsms.Add(f)) {
                    if (pulse != null) pulse("展开子装配：" + Path.GetFileName(f));
                    try {
                        var oc = occ;
                        var childDoc = Attempt("读子装配文档", () => oc.OccurrenceDocument) as A.AssemblyDocument;
                        if (childDoc != null) {
                            loadedDocs[f] = childDoc;
                            WalkAssembly(childDoc, f, depth + 1, discovered, walkedAsms, order, childrenOf, loadedDocs, occMap, pulse);
                        }
                    } catch (Exception e) {
                        Log.Write("BomWalkSub " + f, e);
                        SkippedSubs.Add(Path.GetFileName(f));
                    }
                }
            }
        }

        static bool HasCustomChild(string asmPath, Dictionary<string, List<string>> childrenOf, HashSet<string> visited) {
            if (!visited.Add(asmPath)) return false;
            List<string> kids;
            if (!childrenOf.TryGetValue(asmPath, out kids)) return false;
            foreach (var k in kids) {
                string dft = BomRules.PairDraftPath(k);
                string name = Path.GetFileNameWithoutExtension(k);
                if (dft.Length > 0 || BomRules.HasCompanyDrawingNumber(name)) return true;
                if (k.EndsWith(".asm", StringComparison.OrdinalIgnoreCase) && HasCustomChild(k, childrenOf, visited)) return true;
            }
            return false;
        }

        static void MarkDescendants(string asmPath, string weldmentName, Dictionary<string, List<string>> childrenOf,
            Dictionary<string, string> insideWeldment, HashSet<string> visited) {
            if (!visited.Add(asmPath)) return;
            List<string> kids;
            if (!childrenOf.TryGetValue(asmPath, out kids)) return;
            foreach (var k in kids) {
                if (!insideWeldment.ContainsKey(k)) insideWeldment[k] = weldmentName;
                if (k.EndsWith(".asm", StringComparison.OrdinalIgnoreCase)) MarkDescendants(k, weldmentName, childrenOf, insideWeldment, visited);
            }
        }

        // 从文件夹扫描模型（自动配对同名 .dft，支持递归遍历子文件夹）
        public List<BomItem> CollectFromFolder(string folder, bool recursive, Action<string> pulse) {
            var items = new List<BomItem>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return items;

            var modelFiles = BomRules.ScanFolderModels(folder, recursive);
            string topProject = BomRules.PickTopProject(modelFiles);

            var directOpenDocs = SnapshotDirectOpenDocs();
            Dictionary<string, A.Occurrence> openAsmOccs = null;
            for (int i = 0; i < modelFiles.Count; i++) {
                string f = modelFiles[i];
                if (pulse != null) pulse("扫描文件夹 " + (i + 1) + "/" + modelFiles.Count + "：" + Path.GetFileName(f));
                string dft = BomRules.PairDraftPath(f);
                string why;
                bool selected = BomRules.IsCustomBomPart(f, topProject, dft.Length > 0, out why);
                object loadedDoc;
                directOpenDocs.TryGetValue(NormalizeFullPath(f), out loadedDoc);
                string pathCopy = f;
                Func<object> lazyDoc = app != null ? (Func<object>)(() => FindOpenAsmOccurrenceDoc(pathCopy, ref openAsmOccs)) : null;
                var it = BuildItem(f, dft, 1, selected, why, loadedDoc, lazyDoc);
                it.SubFolder = BomRules.RelativeSubFolder(folder, f);
                ApplyAutoCategory(it);
                items.Add(it);
            }

            return items
                .OrderByDescending(x => x.Selected)
                .ThenBy(x => x.DrawingNo, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.SubFolder, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // 手动添加文件（允许直接挑 .par/.psm/.asm 或 .dft）
        public List<BomItem> CollectFromFiles(IEnumerable<string> paths, Action<string> pulse) {
            var items = new List<BomItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = (paths ?? new string[0]).ToList();
            var directOpenDocs = SnapshotDirectOpenDocs();
            Dictionary<string, A.Occurrence> openAsmOccs = null;
            for (int i = 0; i < list.Count; i++) {
                string raw = list[i];
                if (string.IsNullOrEmpty(raw) || !File.Exists(raw)) continue;
                string model = raw;
                string dft = "";
                bool draftOnly = false;
                if (raw.EndsWith(".dft", StringComparison.OrdinalIgnoreCase)) {
                    dft = raw;
                    model = BomRules.PairModelPathForDraft(raw);
                    if (string.IsNullOrEmpty(model)) { model = raw; draftOnly = true; }
                } else if (BomRules.IsModelExtension(raw)) {
                    dft = BomRules.PairDraftPath(raw);
                } else {
                    continue;
                }
                try { model = Path.GetFullPath(model); } catch { }
                if (!seen.Add(model)) continue;
                if (pulse != null) pulse("读取文件 " + (i + 1) + "/" + list.Count + "：" + Path.GetFileName(model));
                object loadedDoc = null;
                if (!draftOnly) directOpenDocs.TryGetValue(model, out loadedDoc);
                string modelCopy = model;
                Func<object> lazyDoc = (!draftOnly && app != null) ? (Func<object>)(() => FindOpenAsmOccurrenceDoc(modelCopy, ref openAsmOccs)) : null;
                var it = BuildItem(model, dft, 1, !draftOnly, draftOnly ? "独立工程图（仅改名）" : "", loadedDoc, lazyDoc);
                if (!draftOnly) ApplyAutoCategory(it);
                items.Add(it);
            }
            return items;
        }

        // ---------- 读属性与尺寸/质量 ----------

        BomItem BuildItem(string modelPath, string draftPath, int occCount, bool selected, string skipReason, object loadedDoc, Func<object> lazyDocFallback = null) {
            var item = new BomItem {
                Selected = selected,
                ModelPath = modelPath,
                DraftPath = draftPath ?? "",
                OccCount = Math.Max(1, occCount),
                Quantity = Math.Max(1, occCount),
                SkipReason = skipReason ?? "",
                DrawingNo = Path.GetFileNameWithoutExtension(modelPath ?? "")
            };
            ReadProperties(item, loadedDoc, lazyDocFallback);
            if (string.IsNullOrWhiteSpace(item.DrawingNo)) item.DrawingNo = Path.GetFileNameWithoutExtension(modelPath ?? "");
            if (string.IsNullOrWhiteSpace(item.PartName)) item.PartName = item.DrawingNo;
            if (item.PropQuantity > 0) item.Quantity = item.PropQuantity;
            if (!item.BaselineMaterialLoaded) {
                item.BaselineMaterial = item.Material ?? "";
                item.BaselineMaterialLoaded = true;
            }
            item.BaselineChangeReason = item.ChangeReason ?? "正常设计";
            item.BaselineRemark = item.Remark ?? "";
            item.BaselineCode = item.Code ?? "";
            item.IncludeInCodeRequest = string.IsNullOrWhiteSpace(item.Code);
            return item;
        }

        public void ReadProperties(BomItem item, object loadedDoc, Func<object> lazyDocFallback = null) {
            if (item == null || string.IsNullOrEmpty(item.ModelPath)) return;
            var custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var standard = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string material = "", summaryAuthor = "";
            bool hasMmSlot = false;

            object sets = null;
            bool ok = false;
            // 若该文件已作为打开文档、打开工程图引用的模型或已加载子装配在 CAD 内存中，优先读内存实时属性，避免读到未 Ctrl+S 保存的旧磁盘值
            object openDoc = loadedDoc ?? FindDirectOrDraftOpenDoc(item.ModelPath);
            if (openDoc != null) {
                try {
                    string m = "", auth = "";
                    bool mmFlag = false;
                    Attempt("读文档属性", () => { custom.Clear(); standard.Clear(); m = ""; auth = ""; mmFlag = false; ReadDocPropsWithHost(openDoc, custom, standard, ref m, out mmFlag, ref auth); return true; });
                    material = m;
                    hasMmSlot = mmFlag;
                    summaryAuthor = auth;
                    ok = true;
                } catch {
                    custom.Clear();
                    standard.Clear();
                    material = "";
                    hasMmSlot = false;
                    summaryAuthor = "";
                }
            }
            if (!ok) {
                try {
                    sets = Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.FileProperties"));
                    LateCall(sets, "Open", item.ModelPath, true);
                    ReadFilePropsSet(sets, "Custom", custom);
                    PropCardCad.ReadFileStandardProps(sets, standard);
                    material = ReadFileMechanicalMaterial(sets, out hasMmSlot);
                    if (!standard.TryGetValue("作者", out summaryAuthor) || summaryAuthor.Length == 0) {
                        summaryAuthor = ReadFilePropSingle(sets, "SummaryInformation", "作者");
                        if (summaryAuthor.Length == 0) summaryAuthor = ReadFilePropSingle(sets, "SummaryInformation", "Author");
                    }
                    ok = true;
                } catch (Exception e) {
                    // 文件被天工占用（如加密件在已打开装配里被加载导致共享违例 / 属性名称无效）时回退读装配内存实例文档，防止误标读取失败导致整行无法写属性
                    object fallbackDoc = lazyDocFallback != null ? lazyDocFallback() : null;
                    if (fallbackDoc != null) {
                        try {
                            string m = "", auth = "";
                            bool mmFlag = false;
                            Attempt("回退读文档属性", () => { custom.Clear(); standard.Clear(); m = ""; auth = ""; mmFlag = false; ReadDocPropsWithHost(fallbackDoc, custom, standard, ref m, out mmFlag, ref auth); return true; });
                            material = m;
                            hasMmSlot = mmFlag;
                            summaryAuthor = auth;
                            ok = true;
                        } catch (Exception e2) {
                            item.ReadProblem = "读属性失败：" + UnwrapMsg(e2);
                            Log.Write("BomReadDocFallback " + item.ModelPath, e2);
                        }
                    } else {
                        item.ReadProblem = "读属性失败：" + UnwrapMsg(e);
                        Log.Write("BomReadFileProps " + item.ModelPath, e);
                    }
                } finally {
                    CloseFileProperties(sets);
                }
            }

            if (!ok) return;

            ApplyReadPropertiesToItem(item, custom, standard, material, hasMmSlot, summaryAuthor);
        }

        void ApplyReadPropertiesToItem(BomItem item, Dictionary<string, string> custom, Dictionary<string, string> standard, string material, bool hasMmSlot, string summaryAuthor) {
            item.ReadProblem = "";
            item.HasMechanicalMaterialSlot = hasMmSlot;
            item.RawCustomProps.Clear();
            foreach (var kv in custom) item.RawCustomProps[kv.Key] = kv.Value ?? "";
            item.RawStandardProps.Clear();
            if (standard != null) {
                foreach (var kv in standard) item.RawStandardProps[kv.Key] = kv.Value ?? "";
            }

            string partName = FirstNonEmpty(custom, WorkbenchRules.OrderedKeys(new[] { "零件名称", "零件名", "名称", "标题", "Title" }, hostPropCardFields));
            if (partName.Length > 0) item.PartName = partName;

            string dno = FirstNonEmpty(custom, WorkbenchRules.OrderedKeys(new[] { "图号", "零件图号", "代号" }, hostPropCardFields));
            if (dno.Length > 0) {
                item.DrawingNo = WorkbenchRules.ShouldPreferFileNameDrawingNo(item.ModelPath, dno)
                    ? WorkbenchRules.PreferredFileNameDrawingNo(item.ModelPath)
                    : dno;
            }

            // 当文件具备 MechanicalModeling 材料槽位（.par / .psm / SK装配.asm）且该槽位为空、仅 Custom「材料」非空时：
            // 表格展示与清单导出可回退显示 Custom 材料，但 BaselineMaterial 保留真实空的 CAD 槽位基线，
            // 使工作台标记 IsMaterialUnsynced=true，在「写入属性」或重填同名材料时能补写进天工零件材质。
            // 真正缺少 MechanicalModeling 槽位的旧模板（如 GB 公制装配.asm）则仍以 Custom 作为权威材料。
            string mmMat = (material ?? "").Trim();
            string customMat = FirstNonEmpty(custom, "材料", "Material");
            string displayMat = mmMat.Length > 0 ? mmMat : customMat;
            string baselineMat = hasMmSlot ? mmMat : displayMat;
            item.Material = displayMat;
            item.BaselineMaterial = baselineMat;
            item.BaselineMaterialLoaded = true;

            string qtyText = FirstNonEmpty(custom, "数量");
            int q;
            if (int.TryParse(qtyText, out q) && q > 0) item.PropQuantity = q;

            string surf = FirstNonEmpty(custom, WorkbenchRules.OrderedKeys(new[] { "表面处理", "材料处理" }, hostPropCardFields));
            if (surf.Length > 0) item.SurfaceTreatment = surf;

            string batch = FirstNonEmpty(custom, "批次");
            if (batch.Length > 0) item.Batch = batch;

            string prio = FirstNonEmpty(custom, WorkbenchRules.OrderedKeys(new[] { "加工优先等级", "优先等级" }, hostPropCardFields));
            if (prio.Length > 0) item.Priority = prio;

            string remark = FirstNonEmpty(custom, "备注");
            if (remark.Length > 0) item.Remark = remark;

            string change = FirstNonEmpty(custom, "变更原因");
            if (change.Length > 0) item.ChangeReason = change;

            string code = FirstNonEmpty(custom, "编码", "物料编码", "ERP编码");
            if (code.Length > 0) item.Code = code;

            string catText = FirstNonEmpty(custom, WorkbenchRules.OrderedKeys(new[] { "零件八大类", "八大类类别", "八大类" }, hostPropCardFields));
            int cat = BomRules.ParseCategory(catText);
            if (cat >= 1 && cat <= 8) {
                item.Category = cat;
                item.CategoryManual = true;
                item.CategoryReason = "来自属性卡";
            }

            string projHint = FirstNonEmpty(custom, "项目名称");
            if (projHint.Length == 0 && standard != null) {
                string stdProj;
                if (standard.TryGetValue("项目名", out stdProj) && !string.IsNullOrWhiteSpace(stdProj)) projHint = stdProj.Trim();
            }
            item.ProjectNameHint = projHint;

            string designer = "";
            var designerKeys = WorkbenchRules.OrderedKeys(new[] { "设计", "作者", "Author", "设计者" }, hostPropCardFields);
            for (int i = 0; i < designerKeys.Length; i++) {
                string dk = designerKeys[i];
                var dkSpec = PropCardStandardProps.Find(dk);
                if (dkSpec != null && string.Equals(dkSpec.CanonicalKey, "作者", StringComparison.Ordinal) && standard != null) {
                    string stdAuth;
                    if (standard.TryGetValue("作者", out stdAuth) && !string.IsNullOrWhiteSpace(stdAuth) && !IsGenericUser(stdAuth)) {
                        designer = stdAuth.Trim();
                        break;
                    }
                }
                string dv;
                if (custom.TryGetValue(dk, out dv) && !string.IsNullOrWhiteSpace(dv) && !IsGenericUser(dv)) {
                    designer = dv.Trim();
                    break;
                }
            }
            if (designer.Length == 0 && standard != null) {
                string stdAuth;
                if (standard.TryGetValue("作者", out stdAuth) && !string.IsNullOrWhiteSpace(stdAuth) && !IsGenericUser(stdAuth)) {
                    designer = stdAuth.Trim();
                }
            }
            if (designer.Length == 0 && summaryAuthor.Length > 0 && !IsGenericUser(summaryAuthor)) designer = summaryAuthor;
            item.DesignerHint = designer;
        }

        // 极速读取当前在天工里直接打开着（app.Documents 与打开工程图的 ModelLinks）的文档实时内存属性。
        // 零磁盘 I/O、不遍历装配子实例，用于窗口切回前台时毫秒级同步用户在天工属性卡里刚改完的属性。
        public Dictionary<string, object> SnapshotDirectOpenDocs() {
            var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (app == null) return map;
            try {
                var docs = app.Documents;
                for (int i = 1; i <= docs.Count; i++) {
                    object d = docs.Item(i);
                    string p = SafeFullName(d);
                    if (!string.IsNullOrEmpty(p)) {
                        try { p = Path.GetFullPath(p); } catch { }
                        if (!map.ContainsKey(p)) map[p] = d;
                    }
                    var dft = d as D.DraftDocument;
                    if (dft != null) {
                        try {
                            var links = dft.ModelLinks;
                            for (int k = 1; k <= links.Count; k++) {
                                var lk = links.Item(k);
                                string lf = ""; try { lf = lk.FileName; } catch { }
                                if (string.IsNullOrEmpty(lf)) continue;
                                try { lf = Path.GetFullPath(lf); } catch { }
                                if (!map.ContainsKey(lf)) {
                                    object md = null; try { md = lk.ModelDocument; } catch { }
                                    if (md != null) map[lf] = md;
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return map;
        }

        public bool TryReadOpenDocRawProps(object doc, out Dictionary<string, string> custom, out string material, out string summaryAuthor) {
            Dictionary<string, string> ignoredStd;
            bool ignoredMm;
            return TryReadOpenDocRawProps(doc, out custom, out ignoredStd, out material, out ignoredMm, out summaryAuthor);
        }

        public bool TryReadOpenDocRawProps(object doc, out Dictionary<string, string> custom, out string material, out bool hasMechanicalMaterialSlot, out string summaryAuthor) {
            Dictionary<string, string> ignoredStd;
            return TryReadOpenDocRawProps(doc, out custom, out ignoredStd, out material, out hasMechanicalMaterialSlot, out summaryAuthor);
        }

        public bool TryReadOpenDocRawProps(object doc, out Dictionary<string, string> custom, out Dictionary<string, string> standard, out string material, out bool hasMechanicalMaterialSlot, out string summaryAuthor) {
            custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            standard = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            material = "";
            hasMechanicalMaterialSlot = false;
            summaryAuthor = "";
            if (doc == null) return false;
            try {
                var c = custom;
                var std = standard;
                string m = "", auth = "";
                bool mmFlag = false;
                Attempt("读打开文档最新属性", () => { c.Clear(); std.Clear(); m = ""; auth = ""; mmFlag = false; ReadDocPropsWithHost(doc, c, std, ref m, out mmFlag, ref auth); return true; });
                material = m;
                hasMechanicalMaterialSlot = mmFlag;
                summaryAuthor = IsGenericUser(auth) ? "" : auth;
                return true;
            } catch {
                custom.Clear();
                standard.Clear();
                material = "";
                hasMechanicalMaterialSlot = false;
                summaryAuthor = "";
                return false;
            }
        }

        // 手动「刷新属性」：优先读内存文档（含直接打开文档及可选的装配实例内存文档），否则读磁盘 FileProperties
        public bool ReadFreshRawProps(string modelPath, IDictionary<string, object> directOpenDocs, Func<object> lazyDocFallback,
            out Dictionary<string, string> custom, out string material, out string summaryAuthor, out string readProblem) {
            Dictionary<string, string> ignoredStd;
            bool ignoredMm;
            return ReadFreshRawProps(modelPath, directOpenDocs, lazyDocFallback, out custom, out ignoredStd, out material, out ignoredMm, out summaryAuthor, out readProblem);
        }

        public bool ReadFreshRawProps(string modelPath, IDictionary<string, object> directOpenDocs, Func<object> lazyDocFallback,
            out Dictionary<string, string> custom, out string material, out bool hasMechanicalMaterialSlot, out string summaryAuthor, out string readProblem) {
            Dictionary<string, string> ignoredStd;
            return ReadFreshRawProps(modelPath, directOpenDocs, lazyDocFallback, out custom, out ignoredStd, out material, out hasMechanicalMaterialSlot, out summaryAuthor, out readProblem);
        }

        public bool ReadFreshRawProps(string modelPath, IDictionary<string, object> directOpenDocs, Func<object> lazyDocFallback,
            out Dictionary<string, string> custom, out Dictionary<string, string> standard, out string material, out bool hasMechanicalMaterialSlot, out string summaryAuthor, out string readProblem) {
            custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            standard = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            material = "";
            hasMechanicalMaterialSlot = false;
            summaryAuthor = "";
            readProblem = "";
            if (string.IsNullOrEmpty(modelPath)) return false;

            string key = modelPath;
            try { key = Path.GetFullPath(modelPath); } catch { }
            object openDoc = null;
            if (directOpenDocs != null) directOpenDocs.TryGetValue(key, out openDoc);
            if (openDoc == null) openDoc = FindDirectOrDraftOpenDoc(key);
            if (openDoc != null && TryReadOpenDocRawProps(openDoc, out custom, out standard, out material, out hasMechanicalMaterialSlot, out summaryAuthor)) {
                return true;
            }

            object sets = null;
            try {
                sets = Activator.CreateInstance(Type.GetTypeFromProgID("SolidEdge.FileProperties"));
                LateCall(sets, "Open", modelPath, true);
                ReadFilePropsSet(sets, "Custom", custom);
                PropCardCad.ReadFileStandardProps(sets, standard);
                material = ReadFileMechanicalMaterial(sets, out hasMechanicalMaterialSlot);
                string auth;
                if (!standard.TryGetValue("作者", out auth) || auth.Length == 0) {
                    auth = ReadFilePropSingle(sets, "SummaryInformation", "作者");
                    if (auth.Length == 0) auth = ReadFilePropSingle(sets, "SummaryInformation", "Author");
                }
                summaryAuthor = IsGenericUser(auth) ? "" : auth;
                return true;
            } catch (Exception e) {
                object fb = lazyDocFallback != null ? lazyDocFallback() : null;
                if (fb != null && TryReadOpenDocRawProps(fb, out custom, out standard, out material, out hasMechanicalMaterialSlot, out summaryAuthor)) {
                    return true;
                }
                readProblem = "读属性失败：" + UnwrapMsg(e);
                return false;
            } finally {
                CloseFileProperties(sets);
            }
        }

        // 批量读取选中零件的真实外形尺寸和质量（用于八大类准确判别）
        public int LoadMetricsForItems(IList<BomItem> items, Action<string> pulse, Func<bool> shouldStop) {
            return LoadMetricsForItems(items, pulse, shouldStop, (Action<BomItem, Dictionary<string, string>, Dictionary<string, string>, string, bool, string>)null);
        }

        public int LoadMetricsForItems(
            IList<BomItem> items,
            Action<string> pulse,
            Func<bool> shouldStop,
            Action<BomItem, Dictionary<string, string>, string, bool, string> onPropsRead) {
            return LoadMetricsForItems(items, pulse, shouldStop, onPropsRead == null
                ? (Action<BomItem, Dictionary<string, string>, Dictionary<string, string>, string, bool, string>)null
                : (bom, custom, std, mat, hasMm, auth) => onPropsRead(bom, custom, mat, hasMm, auth));
        }

        public int LoadMetricsForItems(
            IList<BomItem> items,
            Action<string> pulse,
            Func<bool> shouldStop,
            Action<BomItem, Dictionary<string, string>, Dictionary<string, string>, string, bool, string> onPropsRead) {
            if (app == null || items == null) return 0;
            int loaded = 0;
            bool oldAlerts = true;
            try { oldAlerts = app.DisplayAlerts; } catch { }
            try {
                try { app.DisplayAlerts = false; } catch { }
                for (int i = 0; i < items.Count; i++) {
                    if (shouldStop != null && shouldStop()) break;
                    var item = items[i];
                    if (item.MetricsLoaded) {
                        ApplyAutoCategory(item);
                        continue;
                    }
                    if (!File.Exists(item.ModelPath)) continue;
                    if (pulse != null) pulse("读取尺寸与重量 " + (i + 1) + "/" + items.Count + "：" + item.ModelFileName);

                    object existing = FindOpenDoc(item.ModelPath);
                    object doc = existing;
                    bool opened = false;
                    try {
                        if (doc == null) {
                            doc = Attempt("打开模型读尺寸", () => app.Documents.Open(item.ModelPath));
                            Idle();
                            opened = doc != null;
                        }
                        if (doc != null) {
                            // 顺便补读之前可能读不到的属性（通过 onPropsRead 统一合并进 WorkbenchRow.Prop，避免只改 BomItem 造成 CanWriteProps/BaselineMaterial 脱节）
                            if (string.IsNullOrEmpty(item.Material) || item.ReadProblem.Length > 0) {
                                var custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                var standard = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                string m = "", auth = "";
                                bool hasMmSlot = false;
                                try {
                                    Attempt("补读打开文档属性", () => {
                                        custom.Clear(); standard.Clear(); m = ""; auth = ""; hasMmSlot = false;
                                        ReadDocPropsWithHost(doc, custom, standard, ref m, out hasMmSlot, ref auth);
                                        return true;
                                    });
                                    string cleanAuth = IsGenericUser(auth) ? "" : auth;
                                    if (onPropsRead != null) {
                                        onPropsRead(item, custom, standard, m, hasMmSlot, cleanAuth);
                                    } else {
                                        ApplyMetricsFallbackProps(item, custom, standard, m, hasMmSlot, cleanAuth);
                                    }
                                } catch { }
                            }
                            if (TryReadOpenMetrics(doc, item)) loaded++;
                            ApplyAutoCategory(item);
                        }
                    } catch (Exception e) {
                        Log.Write("BomMetrics " + item.ModelPath, e);
                    } finally {
                        if (opened && doc != null) CloseDocSafe(doc);
                    }
                }
            } finally {
                try { app.DisplayAlerts = oldAlerts; } catch { }
            }
            return loaded;
        }

        void ApplyMetricsFallbackProps(BomItem item, Dictionary<string, string> custom, Dictionary<string, string> standard, string material, bool hasMmSlot, string summaryAuthor) {
            if (item == null || custom == null) return;
            if (item.ReadProblem.Length > 0) {
                ApplyReadPropertiesToItem(item, custom, standard, material, hasMmSlot, summaryAuthor);
                if (string.IsNullOrWhiteSpace(item.DrawingNo)) item.DrawingNo = Path.GetFileNameWithoutExtension(item.ModelPath ?? "");
                if (string.IsNullOrWhiteSpace(item.PartName)) item.PartName = item.DrawingNo;
                if (item.PropQuantity > 0) item.Quantity = item.PropQuantity;
                return;
            }
            item.HasMechanicalMaterialSlot = hasMmSlot;
            if (item.RawCustomProps.Count == 0 && custom.Count > 0) {
                foreach (var kv in custom) item.RawCustomProps[kv.Key] = kv.Value ?? "";
            }
            if (item.RawStandardProps.Count == 0 && standard != null && standard.Count > 0) {
                foreach (var kv in standard) item.RawStandardProps[kv.Key] = kv.Value ?? "";
            }
            string mmMat = (material ?? "").Trim();
            string customMat = FirstNonEmpty(custom, "材料", "Material");
            string displayMat = mmMat.Length > 0 ? mmMat : customMat;
            string baselineMat = hasMmSlot ? mmMat : displayMat;
            bool userClearedPreviouslyLoadedMat = item.BaselineMaterialLoaded && !string.IsNullOrEmpty(item.BaselineMaterial);
            if (!userClearedPreviouslyLoadedMat && string.IsNullOrEmpty(item.Material) && displayMat.Length > 0) {
                item.Material = displayMat;
            }
            item.BaselineMaterial = baselineMat;
            item.BaselineMaterialLoaded = true;
            string pn = FirstNonEmpty(custom, WorkbenchRules.OrderedKeys(new[] { "零件名称", "零件名" }, hostPropCardFields));
            if (pn.Length > 0 && item.PartName == item.DrawingNo) item.PartName = pn;
        }

        static bool TryReadOpenMetrics(object doc, BomItem item) {
            if (doc == null || item == null) return false;
            bool gotAny = false;
            double dx = 0, dy = 0, dz = 0, mass = 0;

            var asm = doc as A.AssemblyDocument;
            if (asm != null) {
                try {
                    double m = 0, vol = 0, area = 0;
                    Array com = new double[0], cov = new double[0], gm = new double[0], pa1 = new double[0], pa2 = new double[0], pa3 = new double[0], pm = new double[0], rog = new double[0];
                    bool isSick = false, upd = false;
                    asm.PhysicalProperties.GetAssemblyPhysicalProperties(out m, out vol, out area, ref com, ref cov, ref gm, ref pa1, ref pa2, ref pa3, ref pm, ref rog, out isSick, out upd);
                    if (m > 0 && !double.IsNaN(m) && !double.IsInfinity(m)) { mass = m; gotAny = true; }
                } catch { }
                try {
                    double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
                    double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
                    int cnt = 0;
                    int sc = 0, pc = 0, wc = 0;
                    bool collectChildHints = item.AssemblyChildCount == 0;
                    foreach (A.Occurrence occ in asm.Occurrences) {
                        try {
                            if (!occ.Visible || occ.DisplayAsReference) continue;
                            double lx, ly, lz, hx, hy, hz;
                            occ.Range(out lx, out ly, out lz, out hx, out hy, out hz);
                            if (lx < x0) x0 = lx; if (ly < y0) y0 = ly; if (lz < z0) z0 = lz;
                            if (hx > x1) x1 = hx; if (hy > y1) y1 = hy; if (hz > z1) z1 = hz;
                            cnt++;
                            if (collectChildHints) {
                                string cf = "";
                                try { cf = occ.OccurrenceFileName ?? ""; } catch { }
                                if (cf.Length > 0 && !BomRules.IsFastenerOrHardwareName(cf, "")) {
                                    string cmat = "", cpn = "";
                                    try {
                                        object cdoc = occ.OccurrenceDocument;
                                        if (cdoc != null) {
                                            var cc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                                            string ca = "";
                                            ReadDocProps(cdoc, cc, ref cmat, ref ca);
                                            cpn = FirstNonEmpty(cc, "零件名称", "零件名", "名称");
                                        }
                                    } catch { }
                                    if (!BomRules.IsFastenerOrHardwareName(cf, cpn)) {
                                        sc++;
                                        if (BomRules.IsExtrusionProfileChild(cf, cpn, cmat, false)) pc++;
                                        else if (BomRules.IsSteelWeldChild(cf, cpn, cmat)) wc++;
                                    }
                                }
                            }
                        } catch { }
                    }
                    if (collectChildHints && sc > 0) {
                        item.AssemblyChildCount = sc;
                        item.AssemblyProfileChildCount = pc;
                        item.AssemblyWeldSteelChildCount = wc;
                    }
                    if (cnt > 0 && x1 >= x0) {
                        dx = (x1 - x0) * 1000.0; dy = (y1 - y0) * 1000.0; dz = (z1 - z0) * 1000.0;
                        gotAny = true;
                    }
                } catch { }
            } else {
                // PartDocument / SheetMetalDocument
                var bodies = new List<G.Body>();
                try {
                    var part = doc as P.PartDocument;
                    if (part != null) {
                        bodies = AssemblyPart.BodiesOf(part, "", null);
                        if (part.Models.Count > 0) mass = ReadModelMass(part.Models.Item(1));
                    } else if (doc is P.SheetMetalDocument) {
                        bodies = AssemblyPart.SheetBodies(doc, "", null);
                        var sm = (P.SheetMetalDocument)doc;
                        if (sm.Models.Count > 0) mass = ReadModelMass(sm.Models.Item(1));
                    }
                } catch { }
                if (mass > 0) gotAny = true;
                double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
                double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
                int bcnt = 0;
                foreach (var b in bodies) {
                    try {
                        Array lo = new double[3], hi = new double[3];
                        b.GetExactRange(ref lo, ref hi);
                        double lx = Convert.ToDouble(lo.GetValue(0)), ly = Convert.ToDouble(lo.GetValue(1)), lz = Convert.ToDouble(lo.GetValue(2));
                        double hx = Convert.ToDouble(hi.GetValue(0)), hy = Convert.ToDouble(hi.GetValue(1)), hz = Convert.ToDouble(hi.GetValue(2));
                        if (lx < x0) x0 = lx; if (ly < y0) y0 = ly; if (lz < z0) z0 = lz;
                        if (hx > x1) x1 = hx; if (hy > y1) y1 = hy; if (hz > z1) z1 = hz;
                        bcnt++;
                    } catch { }
                }
                if (bcnt > 0 && x1 >= x0) {
                    dx = (x1 - x0) * 1000.0; dy = (y1 - y0) * 1000.0; dz = (z1 - z0) * 1000.0;
                    gotAny = true;
                    item.SolidBodyCount = bcnt;
                    if (doc is P.PartDocument) {
                        TryInspectPartGeometry(doc, bodies, new[] { x0, y0, z0, x1, y1, z1 }, item);
                    }
                }
            }

            if (gotAny) {
                var dims = new[] { Math.Abs(dx), Math.Abs(dy), Math.Abs(dz) };
                Array.Sort(dims);
                item.MinThickMm = dims[0];
                item.MidDimMm = dims[1];
                item.MaxLengthMm = dims[2];
                if (mass > 0) item.MassKg = mass;
                item.MetricsLoaded = true;
            }
            return gotAny;
        }

        // 轻量三维实体特征判别：复用一键出图的 T 型槽铝型材 / 车床回转体识别（限制实体与面数，避免超复杂导入件拖慢）
        static void TryInspectPartGeometry(object doc, List<G.Body> bodies, double[] range, BomItem item) {
            if (doc == null || bodies == null || bodies.Count == 0 || bodies.Count > 4 || range == null || range.Length < 6 || item == null) return;
            try {
                int totalFaces = 0;
                for (int i = 0; i < bodies.Count; i++) {
                    var faces = (G.Faces)bodies[i].get_Faces(G.FeatureTopologyQueryTypeConstants.igQueryAll);
                    totalFaces += faces.Count;
                    if (totalFaces > 1500) return;
                }
                var facts = DrawingModelRead.Facts(doc, range);
                if (facts == null) return;
                if (facts.PartKind == DrawingPartKind.ProfileSingle) {
                    item.GeometryIsProfile = true;
                } else if (facts.PartKind == DrawingPartKind.Lathe) {
                    item.GeometryIsLathe = true;
                }
            } catch { }
        }

        static double ReadModelMass(P.Model model) {
            if (model == null) return 0;
            try {
                double density = 0, accuracy = 0, vol = 0, area = 0, mass = 0, relAcc = 0;
                Array cog = new double[0], cov = new double[0], moi = new double[0], pmoi = new double[0], paxes = new double[0], rog = new double[0];
                int status = 0;
                model.GetPhysicalProperties(out status, out density, out accuracy, out vol, out area, out mass, ref cog, ref cov, ref moi, ref pmoi, ref paxes, ref rog, out relAcc);
                if (mass > 0 && !double.IsNaN(mass) && !double.IsInfinity(mass)) return mass;
            } catch { }
            return 0;
        }

        public static void ApplyAutoCategory(BomItem item) {
            if (item == null || item.CategoryManual) return;
            string reason;
            item.Category = BomRules.ClassifyCategory(item, out reason);
            item.CategoryReason = reason;
        }

        // ---------- 导出全部文件（6 种格式 + 表格 + 可选 ZIP） ----------

        public BomExportSummary Export(BomHeader header, IList<BomItem> selectedItems, BomOptions options,
            Action<int, int, string> onProgress, Action<BomItem> onItemDone, Func<bool> shouldStop) {
            var sw = Stopwatch.StartNew();
            var summary = new BomExportSummary {
                OutputFolder = options.OutputFolder,
                ItemsTotal = selectedItems.Count
            };

            Directory.CreateDirectory(options.OutputFolder);

            // 记下用户原本的活动文档，做完切回去
            object originalActive = null;
            try { originalActive = app != null ? app.ActiveDocument : null; } catch { }
            bool oldAlerts = true;
            try { if (app != null) oldAlerts = app.DisplayAlerts; } catch { }
            bool oldScreen = true;
            bool screenCaptured = false;
            F.AddIn suspendedHostAddIn = null;
            bool hostSuspendTried = false;
            Dictionary<string, A.Occurrence> openAsmOccMap = null;

            try {
                if (app != null) { try { app.DisplayAlerts = false; } catch { } }

                // 1. 先批量复制原三维（.par/.psm/.asm）与 .dft（走非白名单工作器，保持加密头不解密）
                var copyPairs = new List<KeyValuePair<string, string>>();
                var copyItemMap = new Dictionary<string, BomItem>(StringComparer.OrdinalIgnoreCase);
                var skippedExisting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in selectedItems) {
                    string safeBase = BomRules.SanitizeFileName(item.DrawingNo);
                    if (options.IncludeNative3d && File.Exists(item.ModelPath)) {
                        string dst3d = Path.Combine(options.OutputFolder, safeBase + item.ModelExt);
                        if (string.Equals(NormalizeFullPath(item.ModelPath), NormalizeFullPath(dst3d), StringComparison.OrdinalIgnoreCase)) {
                            skippedExisting.Add(dst3d);
                            summary.FilesSkipped++;
                            summary.Warnings.Add(safeBase + item.ModelExt + "：输出目录与源文件相同，已跳过自复制以防覆盖源文件");
                        } else if (options.OverwriteExisting || !File.Exists(dst3d)) {
                            copyPairs.Add(new KeyValuePair<string, string>(item.ModelPath, dst3d));
                            copyItemMap[dst3d] = item;
                        } else {
                            skippedExisting.Add(dst3d);
                            summary.FilesSkipped++;
                        }
                    }
                    if (options.IncludeDraft && item.HasDraft) {
                        string dstDft = Path.Combine(options.OutputFolder, safeBase + ".dft");
                        if (string.Equals(NormalizeFullPath(item.DraftPath), NormalizeFullPath(dstDft), StringComparison.OrdinalIgnoreCase)) {
                            skippedExisting.Add(dstDft);
                            summary.FilesSkipped++;
                            summary.Warnings.Add(safeBase + ".dft：输出目录与源工程图相同，已跳过自复制以防覆盖源文件");
                        } else if (options.OverwriteExisting || !File.Exists(dstDft)) {
                            copyPairs.Add(new KeyValuePair<string, string>(item.DraftPath, dstDft));
                            copyItemMap[dstDft] = item;
                        } else {
                            skippedExisting.Add(dstDft);
                            summary.FilesSkipped++;
                        }
                    }
                }

                var copiedOk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (copyPairs.Count > 0) {
                    if (onProgress != null) onProgress(0, selectedItems.Count, "复制原三维与工程图（保持加密状态）…");
                    string copyErr;
                    int done = CopyFilesSafe(copyPairs, out copyErr);
                    for (int k = 0; k < done && k < copyPairs.Count; k++) {
                        copiedOk.Add(copyPairs[k].Value);
                        summary.FilesExported++;
                    }
                    if (copyErr.Length > 0) {
                        summary.Errors.Add(copyErr);
                        summary.FilesFailed += Math.Max(1, copyPairs.Count - done);
                    }
                }

                // 2. 逐个零件导出 .step / 缩略图 / .dwg / .pdf / .jpg
                for (int i = 0; i < selectedItems.Count; i++) {
                    if (shouldStop != null && shouldStop()) { summary.Cancelled = true; break; }
                    var item = selectedItems[i];
                    string safeBase = BomRules.SanitizeFileName(item.DrawingNo);
                    int okCount = 0;
                    int expectCount = 0;
                    var itemNotes = new List<string>();

                    if (options.IncludeNative3d) {
                        expectCount++;
                        string dst3d = Path.Combine(options.OutputFolder, safeBase + item.ModelExt);
                        // 必须以本次真实复制成功（copiedOk）或明确跳过已存在（skippedExisting）为准，不能靠 File.Exists 把失败残留的旧文件误判为完成
                        if (copiedOk.Contains(dst3d) || skippedExisting.Contains(dst3d)) okCount++;
                        else itemNotes.Add(File.Exists(item.ModelPath) ? "复制原三维失败" : "缺原三维");
                    }
                    if (options.IncludeDraft) {
                        expectCount++;
                        string dstDft = Path.Combine(options.OutputFolder, safeBase + ".dft");
                        if (!item.HasDraft) itemNotes.Add("无 .dft");
                        else if (copiedOk.Contains(dstDft) || skippedExisting.Contains(dstDft)) okCount++;
                        else itemNotes.Add("复制 .dft 失败");
                    }

                    // 2a. 三维模型：STEP + 缩略图 + 尺寸重量（只需打开一次）
                    string dstStep = Path.Combine(options.OutputFolder, safeBase + ".step");
                    bool needStep = options.IncludeStep && (options.OverwriteExisting || !File.Exists(dstStep));
                    if (options.IncludeStep) {
                        expectCount++;
                        if (!needStep && File.Exists(dstStep)) { okCount++; summary.FilesSkipped++; }
                    }
                    bool needThumb = options.IncludeThumbnails && (item.ThumbnailPng == null || item.ThumbnailPng.Length == 0);
                    bool needMetrics = !item.MetricsLoaded && !item.CategoryManual;

                    if ((needStep || needThumb || needMetrics) && File.Exists(item.ModelPath) && app != null) {
                        if (onProgress != null) onProgress(i, selectedItems.Count, "(" + (i + 1) + "/" + selectedItems.Count + ") 导出三维：" + safeBase + ".step");
                        object existing = FindOpenDoc(item.ModelPath);
                        object doc = existing;
                        bool opened = false;
                        try {
                            if (doc == null) {
                                EnsureHostAddInSuspended(ref suspendedHostAddIn, ref hostSuspendTried);
                                SetScreenUpdating(false, ref oldScreen, ref screenCaptured);
                                doc = Attempt("打开三维模型", () => app.Documents.Open(item.ModelPath));
                                Idle();
                                opened = doc != null;
                            }
                            if (doc != null) {
                                if (needMetrics) {
                                    TryReadOpenMetrics(doc, item);
                                    ApplyAutoCategory(item);
                                }
                                if (needStep) {
                                    string stepLog = Path.ChangeExtension(dstStep, ".log");
                                    bool hadStepLog = File.Exists(stepLog);
                                    try {
                                        DateTime prevUtc;
                                        bool hadOld = PrepareOverwriteTarget(dstStep, out prevUtc);
                                        var d3 = (F.SolidEdgeDocument)doc;
                                        Attempt("导出 STEP", () => { d3.SaveCopyAs(dstStep); return true; });
                                        if (VerifyExportWritten(dstStep, hadOld, prevUtc)) { okCount++; summary.FilesExported++; }
                                        else { summary.FilesFailed++; itemNotes.Add("STEP 未写出"); }
                                    } catch (Exception e) {
                                        summary.FilesFailed++;
                                        itemNotes.Add("STEP 失败");
                                        summary.Errors.Add(safeBase + ".step：" + UnwrapMsg(e));
                                        Log.Write("BomStep " + item.ModelPath, e);
                                    } finally {
                                        // 天工导出 STEP 会在旁边自动生成一个同名 .log，不是清单交付物，清理掉
                                        if (!hadStepLog && File.Exists(stepLog)) { try { File.Delete(stepLog); } catch { } }
                                    }
                                }
                                if (needThumb) {
                                    try {
                                        PreviewMesh mesh = doc is A.AssemblyDocument
                                            ? PreviewMesh.Build((A.AssemblyDocument)doc, null)
                                            : PreviewMesh.BuildSingle(doc);
                                        item.ThumbnailPng = MeshView.RenderPng(mesh, 260, 195);
                                        if (item.ThumbnailPng != null && item.ThumbnailPng.Length > 0) summary.ThumbnailsRendered++;
                                    } catch (Exception e) {
                                        Log.Write("BomThumb " + item.ModelPath, e);
                                    }
                                }
                            }
                        } catch (Exception e) {
                            if (needStep) { summary.FilesFailed++; itemNotes.Add("打开三维失败"); }
                            summary.Errors.Add(safeBase + " 打开三维失败：" + UnwrapMsg(e));
                            Log.Write("BomOpen3d " + item.ModelPath, e);
                        } finally {
                            if (opened && doc != null) {
                                CloseDocSafe(doc);
                                Idle();
                            }
                        }
                    }

                    // 2b. 二维工程图：DWG / PDF / JPG（只需打开一次 .dft）
                    string dstDwg = Path.Combine(options.OutputFolder, safeBase + ".dwg");
                    string dstPdf = Path.Combine(options.OutputFolder, safeBase + ".pdf");
                    string dstJpg = Path.Combine(options.OutputFolder, safeBase + ".jpg");

                    bool needDwg = options.IncludeDwg && item.HasDraft && (options.OverwriteExisting || !File.Exists(dstDwg));
                    bool needPdf = options.IncludePdf && item.HasDraft && (options.OverwriteExisting || !File.Exists(dstPdf));
                    bool needJpg = options.IncludeJpg && item.HasDraft && (options.OverwriteExisting || !File.Exists(dstJpg));

                    if (options.IncludeDwg) { expectCount++; if (!needDwg && item.HasDraft && File.Exists(dstDwg)) { okCount++; summary.FilesSkipped++; } }
                    if (options.IncludePdf) { expectCount++; if (!needPdf && item.HasDraft && File.Exists(dstPdf)) { okCount++; summary.FilesSkipped++; } }
                    if (options.IncludeJpg) { expectCount++; if (!needJpg && item.HasDraft && File.Exists(dstJpg)) { okCount++; summary.FilesSkipped++; } }

                    string exportedDft = Path.Combine(options.OutputFolder, safeBase + ".dft");
                    bool exportedDftRefreshed = false;
                    // 单零件导出且原 .dft 未打开、对应三维模型无未保存内存改动时，直接打开新复制的 exportedDft 一次完成刷新保存与 DWG/PDF/JPG，
                    // 避免同一零件的 .dft 被打开两次；装配图与已打开/脏文档仍从源 .dft 出二维，再独立刷新 exportedDft 缓存。
                    bool canUseExportedDraft = options.IncludeDraft
                        && !item.IsAssembly
                        && copiedOk.Contains(exportedDft)
                        && File.Exists(exportedDft)
                        && app != null
                        && FindOpenDoc(item.DraftPath) == null
                        && FindOpenDoc(exportedDft) == null
                        && !IsModelOpenAndDirty(item.ModelPath, ref openAsmOccMap);

                    if ((needDwg || needPdf || needJpg) && item.HasDraft && app != null) {
                        if (onProgress != null) onProgress(i, selectedItems.Count, "(" + (i + 1) + "/" + selectedItems.Count + ") 导出工程图：" + safeBase + " (DWG/PDF/JPG)");
                        string draftToOpen = canUseExportedDraft ? exportedDft : item.DraftPath;
                        object existing = canUseExportedDraft ? null : FindOpenDoc(item.DraftPath);
                        object doc = existing;
                        bool opened = false;
                        try {
                            if (doc == null) {
                                EnsureHostAddInSuspended(ref suspendedHostAddIn, ref hostSuspendTried);
                                SetScreenUpdating(false, ref oldScreen, ref screenCaptured);
                                if (canUseExportedDraft) ClearReadOnlySafe(exportedDft);
                                doc = Attempt("打开工程图", () => app.Documents.Open(draftToOpen));
                                Idle();
                                opened = doc != null;
                            }
                            var dft = doc as D.DraftDocument;
                            if (dft != null) {
                                RefreshDraftPropertyText(dft);
                                if (canUseExportedDraft) {
                                    // 在 ExportDraftJpg 切页/缩放前、且 IntelligentTool 已暂停且 ScreenUpdating=false 时直接落盘缓存
                                    try {
                                        Attempt("保存导出工程图缓存", () => { dft.Save(); return true; });
                                        Idle();
                                    } catch (Exception saveEx) {
                                        summary.Warnings.Add(safeBase + ".dft 标题栏缓存刷新失败（文件已导出）：" + UnwrapMsg(saveEx));
                                        Log.Write("BomRefreshExportDft " + exportedDft, saveEx);
                                    }
                                    exportedDftRefreshed = true;
                                }
                                if (needDwg) {
                                    try {
                                        DateTime prevUtc;
                                        bool hadOld = PrepareOverwriteTarget(dstDwg, out prevUtc);
                                        Attempt("导出 DWG", () => { dft.SaveCopyAs(dstDwg); return true; });
                                        if (VerifyExportWritten(dstDwg, hadOld, prevUtc)) { okCount++; summary.FilesExported++; }
                                        else { summary.FilesFailed++; itemNotes.Add("DWG 未写出"); }
                                    } catch (Exception e) {
                                        summary.FilesFailed++; itemNotes.Add("DWG 失败");
                                        summary.Errors.Add(safeBase + ".dwg：" + UnwrapMsg(e));
                                        Log.Write("BomDwg " + draftToOpen, e);
                                    }
                                }
                                if (needPdf) {
                                    try {
                                        DateTime prevUtc;
                                        bool hadOld = PrepareOverwriteTarget(dstPdf, out prevUtc);
                                        Attempt("导出 PDF", () => { dft.SaveCopyAs(dstPdf); return true; });
                                        if (VerifyExportWritten(dstPdf, hadOld, prevUtc)) { okCount++; summary.FilesExported++; }
                                        else { summary.FilesFailed++; itemNotes.Add("PDF 未写出"); }
                                    } catch (Exception e) {
                                        summary.FilesFailed++; itemNotes.Add("PDF 失败");
                                        summary.Errors.Add(safeBase + ".pdf：" + UnwrapMsg(e));
                                        Log.Write("BomPdf " + draftToOpen, e);
                                    }
                                }
                                if (needJpg) {
                                    try {
                                        DateTime prevUtc;
                                        bool hadOld = PrepareOverwriteTarget(dstJpg, out prevUtc);
                                        // SheetWindow.SaveAsImage 需要开启窗口重绘才能渲染完整图像（避免白图），导出后立刻恢复隐藏刷新
                                        SetScreenUpdating(true, ref oldScreen, ref screenCaptured);
                                        try {
                                            if (ExportDraftJpg(dft, dstJpg) && VerifyExportWritten(dstJpg, hadOld, prevUtc)) { okCount++; summary.FilesExported++; }
                                            else { summary.FilesFailed++; itemNotes.Add("JPG 未写出"); }
                                        } finally {
                                            if (opened) SetScreenUpdating(false, ref oldScreen, ref screenCaptured);
                                        }
                                    } catch (Exception e) {
                                        summary.FilesFailed++; itemNotes.Add("JPG 失败");
                                        summary.Errors.Add(safeBase + ".jpg：" + UnwrapMsg(e));
                                        Log.Write("BomJpg " + draftToOpen, e);
                                    }
                                }
                            }
                        } catch (Exception e) {
                            if (canUseExportedDraft) exportedDftRefreshed = true;
                            int missed = (needDwg ? 1 : 0) + (needPdf ? 1 : 0) + (needJpg ? 1 : 0);
                            summary.FilesFailed += missed;
                            itemNotes.Add("打开 .dft 失败");
                            summary.Errors.Add(safeBase + ".dft 打开失败：" + UnwrapMsg(e));
                            Log.Write("BomOpenDft " + draftToOpen, e);
                        } finally {
                            if (opened && doc != null) {
                                CloseDocSafe(doc);
                                Idle();
                            }
                        }
                    } else if (!item.HasDraft && (options.IncludeDwg || options.IncludePdf || options.IncludeJpg)) {
                        if (!itemNotes.Contains("无 .dft")) itemNotes.Add("无 .dft（已跳过二维导出）");
                        summary.Warnings.Add(safeBase + " 缺少同名 .dft，跳过二维格式导出");
                    }

                    // 2c. 若前面未在 2b 合并完成，则单独刷新并保存本次新复制出来的 .dft 副本属性文本缓存，确保离线打开时标题栏显示最新属性，且绝不改动源 .dft
                    if (!exportedDftRefreshed && options.IncludeDraft && item.HasDraft && app != null && copiedOk.Contains(exportedDft)) {
                        if (!(needDwg || needPdf || needJpg) && onProgress != null) {
                            onProgress(i, selectedItems.Count, "(" + (i + 1) + "/" + selectedItems.Count + ") 刷新导出工程图：" + safeBase + ".dft");
                        }
                        EnsureHostAddInSuspended(ref suspendedHostAddIn, ref hostSuspendTried);
                        SetScreenUpdating(false, ref oldScreen, ref screenCaptured);
                        RefreshAndSaveExportedDraft(exportedDft, safeBase, summary);
                    }

                    if (okCount == expectCount && expectCount > 0) summary.ItemsComplete++;
                    item.ExportStatus = okCount + "/" + expectCount + (itemNotes.Count > 0 ? "（" + string.Join("，", itemNotes.ToArray()) + "）" : " 完成");
                    if (onItemDone != null) onItemDone(item);
                    if (onProgress != null) onProgress(i + 1, selectedItems.Count, "已完成 " + (i + 1) + "/" + selectedItems.Count + "：" + safeBase);
                }

                // 3. 生成《加工件清单.xlsx》
                if (!summary.Cancelled && options.IncludeProcessingList) {
                    if (onProgress != null) onProgress(selectedItems.Count, selectedItems.Count, "正在生成《加工件清单》表格…");
                    string xlsxPath = Path.Combine(options.OutputFolder, BomRules.SuggestListFileName(header));
                    try {
                        BomXlsxWriter.WriteProcessingList(xlsxPath, header, selectedItems, options);
                        summary.ListXlsxPath = xlsxPath;
                    } catch (Exception e) {
                        summary.Errors.Add("生成加工件清单失败：" + e.Message);
                        Log.Write("BomWriteList", e);
                    }
                }

                // 4. 可选生成《编码申请-加工件.xlsx》（仅包含同时勾选「选」和「编码申请」的零件，允许跳过库内已有编码的标准件）
                if (!summary.Cancelled && options.IncludeCodeRequest) {
                    var codeItems = BomRules.FilterCodeRequestItems(selectedItems);
                    summary.CodeRequestItemsCount = codeItems.Count;
                    if (codeItems.Count == 0) {
                        summary.Warnings.Add("未勾选需要申请编码的零件，已跳过生成《编码申请-加工件.xlsx》");
                    } else {
                        if (onProgress != null) onProgress(selectedItems.Count, selectedItems.Count, "正在生成《编码申请-加工件》表格（" + codeItems.Count + " 件）…");
                        string codePath = Path.Combine(options.OutputFolder, BomRules.SuggestCodeFileName());
                        try {
                            BomXlsxWriter.WriteCodeRequest(codePath, codeItems, options.CustomCodeTemplate);
                            summary.CodeXlsxPath = codePath;
                        } catch (Exception e) {
                            summary.Errors.Add("生成编码申请表失败：" + e.Message);
                            Log.Write("BomWriteCode", e);
                        }
                    }
                }

                // 5. 可选打包同名 .zip
                if (!summary.Cancelled && options.CreateZip) {
                    if (onProgress != null) onProgress(selectedItems.Count, selectedItems.Count, "正在打包 .zip 压缩包…");
                    try {
                        string trimmed = options.OutputFolder.TrimEnd('\\', '/');
                        string zipPath = trimmed + ".zip";
                        CreateFolderZip(trimmed, zipPath);
                        summary.ZipPath = zipPath;
                    } catch (Exception e) {
                        summary.Errors.Add("打包 ZIP 失败：" + e.Message);
                        Log.Write("BomWriteZip", e);
                    }
                }
            } finally {
                if (app != null) {
                    if (screenCaptured) { try { app.ScreenUpdating = oldScreen; } catch { } }
                    try { app.DisplayAlerts = oldAlerts; } catch { }
                    if (suspendedHostAddIn != null) {
                        RestoreHostAddIn(suspendedHostAddIn, originalActive);
                    } else if (originalActive != null) {
                        try { ((F.SolidEdgeDocument)originalActive).Activate(); } catch { }
                    }
                }
                sw.Stop();
                summary.ElapsedMs = sw.ElapsedMilliseconds;
            }

            Log.Write("QuickBomExport", summary.ShortSummary());
            return summary;
        }

        void SetScreenUpdating(bool value, ref bool oldScreen, ref bool screenCaptured) {
            if (app == null) return;
            try {
                if (!screenCaptured) {
                    oldScreen = app.ScreenUpdating;
                    screenCaptured = true;
                }
                if (app.ScreenUpdating != value) app.ScreenUpdating = value;
            } catch { }
        }

        void EnsureHostAddInSuspended(ref F.AddIn suspended, ref bool tried) {
            if (tried || app == null) return;
            tried = true;
            try {
                F.AddIn target = Attempt("查找天工内置属性卡插件", () => {
                    var addIns = app.AddIns;
                    for (int i = 1; i <= addIns.Count; i++) {
                        var a = addIns.Item(i);
                        string guid = "";
                        try { guid = a.GUID ?? ""; } catch { }
                        if (string.Equals(guid, IntelligentToolAddInGuid, StringComparison.OrdinalIgnoreCase)) return a;
                    }
                    return null;
                });
                if (target == null) return;
                bool connected = false;
                try { connected = target.Connect; } catch { }
                if (!connected) return;
                Attempt("导出期间暂停天工内置属性卡", () => { target.Connect = false; return true; });
                Idle();
                suspended = target;
            } catch (Exception e) {
                Log.Write("BomSuspendHost", e);
            }
        }

        void RestoreHostAddIn(F.AddIn addIn, object originalActive) {
            if (addIn == null) return;
            try {
                Attempt("恢复天工内置属性卡连接", () => { addIn.Connect = true; return true; });
                Idle();
                if (originalActive != null && app != null) {
                    RefreshHostCardAfterReconnect(originalActive);
                }
            } catch (Exception e) {
                Log.Write("BomRestoreHost", e);
            }
        }

        void RefreshHostCardAfterReconnect(object originalActive) {
            if (app == null || originalActive == null) return;
            string origName = SafeFullName(originalActive);
            bool inPlace = false;
            try {
                object ip = originalActive.GetType().InvokeMember("InPlaceActivated", BindingFlags.GetProperty, null, originalActive, null);
                if (ip is bool) inPlace = (bool)ip;
            } catch { }
            if (inPlace) return;

            bool oldAlerts = true, alertsChanged = false;
            bool oldScreen = true, screenChanged = false;
            try {
                try { oldAlerts = app.DisplayAlerts; app.DisplayAlerts = false; alertsChanged = true; } catch { }
                try { oldScreen = app.ScreenUpdating; app.ScreenUpdating = false; screenChanged = true; } catch { }

                object cur = null;
                try { cur = app.ActiveDocument; } catch { }
                bool alreadyActive = cur != null && origName.Length > 0
                    && string.Equals(SafeFullName(cur), origName, StringComparison.OrdinalIgnoreCase);

                if (!alreadyActive) {
                    Attempt("恢复原活动文档以重建属性卡", () => { ((F.SolidEdgeDocument)originalActive).Activate(); return true; });
                    Idle();
                    return;
                }

                object other = null;
                try {
                    var docs = app.Documents;
                    for (int i = 1; i <= docs.Count; i++) {
                        object d = docs.Item(i);
                        if (d != null && !string.Equals(SafeFullName(d), origName, StringComparison.OrdinalIgnoreCase) && HasDocumentWindow(d)) {
                            other = d;
                            break;
                        }
                    }
                } catch { }

                if (other != null) {
                    Attempt("切换文档以刷新属性卡", () => { ((F.SolidEdgeDocument)other).Activate(); return true; });
                    Idle();
                    Attempt("切回原活动文档以重建属性卡", () => { ((F.SolidEdgeDocument)originalActive).Activate(); return true; });
                    Idle();
                } else {
                    object tmpDoc = null;
                    try {
                        tmpDoc = Attempt("新建临时空白文档以触发属性卡重建", () => app.Documents.Add("SolidEdge.PartDocument"));
                        Idle();
                    } finally {
                        if (tmpDoc != null) {
                            CloseDocSafe(tmpDoc);
                            Idle();
                        }
                    }
                    try { Attempt("恢复激活原文档", () => { ((F.SolidEdgeDocument)originalActive).Activate(); return true; }); } catch { }
                    Idle();
                }
            } catch (Exception e) {
                Log.Write("BomRefreshHostUi", e);
            } finally {
                if (screenChanged) { try { app.ScreenUpdating = oldScreen; } catch { } }
                if (alertsChanged) { try { app.DisplayAlerts = oldAlerts; } catch { } }
            }
        }

        static bool HasDocumentWindow(object doc) {
            if (doc == null) return false;
            try {
                object wins = doc.GetType().InvokeMember("Windows", BindingFlags.GetProperty, null, doc, null);
                if (wins == null) return false;
                return Convert.ToInt32(wins.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, wins, null)) > 0;
            } catch { return false; }
        }

        bool IsModelOpenAndDirty(string modelPath, ref Dictionary<string, A.Occurrence> occMap) {
            if (app == null || string.IsNullOrEmpty(modelPath)) return false;
            object doc = FindDirectOrDraftOpenDoc(modelPath) ?? FindOpenAsmOccurrenceDoc(modelPath, ref occMap);
            if (doc == null) return false;
            try {
                object v = doc.GetType().InvokeMember("Dirty", BindingFlags.GetProperty, null, doc, null);
                return v is bool && (bool)v;
            } catch {
                return true;
            }
        }

        static void ClearReadOnlySafe(string path) {
            try {
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            } catch { }
        }

        // 导出 DWG/PDF/JPG 前刷新工程图属性文本缓存，确保标题栏显示最新写入的作者/零件名/图号/材料
        void RefreshDraftPropertyText(D.DraftDocument dft) {
            if (dft == null) return;
            try {
                Attempt("刷新工程图属性文本缓存", () => { dft.UpdatePropertyTextCacheAndDisplay(); return true; });
                Idle();
                return;
            } catch { }
            try {
                Attempt("刷新工程图属性显示", () => { dft.UpdatePropertyTextDisplay(); return true; });
                Idle();
            } catch { }
        }

        // 刷新并保存导出的 .dft 副本（绝不触碰源 .dft），使离线查看或发外协时标题栏缓存文本与最新零件属性一致
        void RefreshAndSaveExportedDraft(string exportedDft, string safeBase, BomExportSummary summary) {
            if (app == null || string.IsNullOrEmpty(exportedDft) || !File.Exists(exportedDft)) return;
            object existing = FindOpenDoc(exportedDft);
            object doc = existing;
            bool opened = false;
            try {
                ClearReadOnlySafe(exportedDft);
                if (doc == null) {
                    doc = Attempt("打开导出工程图", () => app.Documents.Open(exportedDft));
                    Idle();
                    opened = doc != null;
                }
                var dft = doc as D.DraftDocument;
                if (dft != null) {
                    RefreshDraftPropertyText(dft);
                    Attempt("保存导出工程图缓存", () => { dft.Save(); return true; });
                    Idle();
                }
            } catch (Exception e) {
                summary.Warnings.Add(safeBase + ".dft 标题栏缓存刷新失败（文件已导出）：" + UnwrapMsg(e));
                Log.Write("BomRefreshExportDft " + exportedDft, e);
            } finally {
                if (opened && doc != null) {
                    CloseDocSafe(doc);
                    Idle();
                }
            }
        }

        // 用 SheetWindow.SaveAsImage 导出清晰的工程图 JPG（多工作页时第 2 页起另存为 _2.jpg）
        bool ExportDraftJpg(D.DraftDocument dft, string jpgPath) {
            try { dft.Activate(); } catch { }
            Idle();

            var workingSheets = new List<D.Sheet>();
            try {
                var ws = dft.Sections.WorkingSection.Sheets;
                for (int s = 1; s <= ws.Count; s++) workingSheets.Add(ws.Item(s));
            } catch {
                try { if (dft.ActiveSheet != null) workingSheets.Add(dft.ActiveSheet); } catch { }
            }
            if (workingSheets.Count == 0) return false;

            D.Sheet origSheet = null;
            try { origSheet = dft.ActiveSheet; } catch { }
            bool firstOk = false;
            string dir = Path.GetDirectoryName(jpgPath);
            string stem = Path.GetFileNameWithoutExtension(jpgPath);

            try {
                for (int idx = 0; idx < workingSheets.Count; idx++) {
                    var sheet = workingSheets[idx];
                    try { sheet.Activate(); } catch { }
                    Idle();
                    D.SheetWindow win = null;
                    try { if (dft.Windows.Count > 0) win = dft.Windows.Item(1) as D.SheetWindow; } catch { }
                    if (win == null) { try { win = app.ActiveWindow as D.SheetWindow; } catch { } }
                    if (win == null) throw new InvalidOperationException("拿不到工程图窗口（SheetWindow）");

                    int imgW = 1920, imgH = 1080;
                    try {
                        double sw = sheet.SheetSetup.SheetWidth;
                        double sh = sheet.SheetSetup.SheetHeight;
                        if (sw > 0 && sh > 0) {
                            if (sh > sw) { imgW = 1358; imgH = 1920; }
                            else { imgW = 1920; imgH = Math.Max(1080, (int)Math.Round(1920.0 * sh / sw)); }
                        }
                    } catch { }

                    string target = idx == 0 ? jpgPath : Path.Combine(dir, stem + "_" + (idx + 1) + ".jpg");
                    var w = win;
                    Attempt("导出 JPG", () => {
                        try { w.FitEx(D.SheetFitConstants.igFitSheet); } catch { }
                        Idle();
                        w.SaveAsImage(target, imgW, imgH, 1.0, 24, F.SeImageQualityType.seImageQualityHigh, false);
                        return true;
                    });
                    if (idx == 0 && IsValidJpeg(target)) firstOk = true;
                }
            } finally {
                if (workingSheets.Count > 1 && origSheet != null) {
                    try { origSheet.Activate(); Idle(); } catch { }
                }
            }
            return firstOk;
        }

        static bool IsValidJpeg(string path) {
            try {
                if (!File.Exists(path)) return false;
                var b = new byte[2];
                using (var fs = File.OpenRead(path)) return fs.Read(b, 0, 2) == 2 && b[0] == 0xFF && b[1] == 0xD8;
            } catch { return false; }
        }

        // ---------- DLP 安全复制（非白名单进程 SuiteRenameWorker.exe --copy） ----------

        static int CopyFilesSafe(List<KeyValuePair<string, string>> pairs, out string why) {
            why = "";
            if (pairs.Count == 0) return 0;
            string exe = Path.Combine(Path.GetDirectoryName(typeof(BomCad).Assembly.Location), "SuiteRenameWorker.exe");
            if (File.Exists(exe)) {
                string tmp = Path.Combine(Path.GetTempPath(), "tg-bomcopy-" + Guid.NewGuid().ToString("N"));
                string list = tmp + ".txt", answer = tmp + ".out";
                try {
                    File.WriteAllLines(list, pairs.Select(p => p.Key + "\t" + p.Value).ToArray(), new UTF8Encoding(false));
                    var psi = new ProcessStartInfo(exe, "--copy \"" + list + "\" \"" + answer + "\"") { UseShellExecute = false, CreateNoWindow = true };
                    using (var p = Process.Start(psi)) {
                        var limit = Stopwatch.StartNew();
                        while (!p.WaitForExit(100)) {
                            try { System.Windows.Forms.Application.DoEvents(); } catch { }
                            if (limit.Elapsed.TotalMinutes > 5) { try { p.Kill(); } catch { } break; }
                        }
                    }
                    var lines = File.Exists(answer) ? File.ReadAllLines(answer, Encoding.UTF8) : new string[0];
                    int done = 0;
                    var head = lines.Length > 0 ? lines[0].Split(' ') : new string[0];
                    if (head.Length == 2) int.TryParse(head[1], out done);
                    if (head.Length != 2 || head[0] != "OK") {
                        why = "复制原模型/工程图失败：" + (lines.Length > 1 ? lines[1] : "工作器未回报结果");
                    }
                    return Math.Min(done, pairs.Count);
                } catch (Exception e) {
                    Log.Write("BomCopyWorker", e);
                    why = "复制原模型/工程图失败：" + e.Message;
                    return 0;
                } finally {
                    try { File.Delete(list); } catch { }
                    try { File.Delete(answer); } catch { }
                }
            }

            // 找不到工作器（极端环境）：仅在源文件不是加密文件时退回直接复制；加密文件拒绝在白名单进程里复制
            int ok = 0;
            foreach (var pair in pairs) {
                if (HasTsdHeader(pair.Key)) {
                    why = "找不到 SuiteRenameWorker.exe，为防止加密文件被解密，已停止复制原模型/工程图。";
                    return ok;
                }
                try {
                    string d = Path.GetDirectoryName(pair.Value);
                    if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
                    File.Copy(pair.Key, pair.Value, true);
                    ok++;
                } catch (Exception e) {
                    why = "复制失败（" + Path.GetFileName(pair.Key) + "）：" + e.Message;
                    return ok;
                }
            }
            return ok;
        }

        static bool HasTsdHeader(string path) {
            try {
                var b = new byte[11];
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    if (s.Read(b, 0, b.Length) < b.Length) return false;
                }
                return Encoding.ASCII.GetString(b) == "%TSD-Header";
            } catch { return false; }
        }

        static void CreateFolderZip(string folder, string zipPath) {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create)) {
                foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) {
                    string rel = file.Substring(folder.Length).TrimStart('\\', '/').Replace('\\', '/');
                    z.CreateEntryFromFile(file, rel, CompressionLevel.Optimal);
                }
            }
        }

        // ---------- 辅助 COM / 属性 ----------

        // 覆盖导出前尝试移除旧目标文件；若删不掉则记录旧时间戳，导出后校验确实写出了新文件，避免残留旧文件造成误报完成
        static bool PrepareOverwriteTarget(string dst, out DateTime prevUtc) {
            prevUtc = DateTime.MinValue;
            if (!File.Exists(dst)) return false;
            try { prevUtc = File.GetLastWriteTimeUtc(dst); } catch { }
            try { File.Delete(dst); return false; }
            catch { return true; }
        }

        static bool VerifyExportWritten(string dst, bool hadUnremovedOld, DateTime prevUtc) {
            if (!File.Exists(dst)) return false;
            if (!hadUnremovedOld) return true;
            try { return File.GetLastWriteTimeUtc(dst) != prevUtc; }
            catch { return false; }
        }

        // 关闭批量打开的临时文档时带 COM 忙碌重试并记日志，防止大批量导出遇瞬时忙泄漏文档窗口
        void CloseDocSafe(object doc) {
            if (doc == null) return;
            try {
                Attempt("关闭临时文档", () => { ((F.SolidEdgeDocument)doc).Close(false); return true; });
            } catch (Exception e) {
                Log.Write("BomCloseDoc " + SafeFullName(doc), e);
            }
        }

        static string NormalizeFullPath(string path) {
            if (string.IsNullOrEmpty(path)) return "";
            try { return Path.GetFullPath(path); } catch { return path; }
        }

        object FindOpenAsmOccurrenceDoc(string path, ref Dictionary<string, A.Occurrence> occMap) {
            if (app == null || string.IsNullOrEmpty(path)) return null;
            if (occMap == null) {
                occMap = new Dictionary<string, A.Occurrence>(StringComparer.OrdinalIgnoreCase);
                var seenAsms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in SnapshotDirectOpenDocs()) {
                    var asm = kv.Value as A.AssemblyDocument;
                    if (asm != null && seenAsms.Add(kv.Key)) {
                        WalkOpenAsmOccurrencesForFallback(asm, occMap, seenAsms, 0);
                    }
                }
            }
            A.Occurrence occ;
            if (!occMap.TryGetValue(NormalizeFullPath(path), out occ) || occ == null) return null;
            try { var oc = occ; return Attempt("回退读打开装配实例文档", () => oc.OccurrenceDocument); } catch { return null; }
        }

        void WalkOpenAsmOccurrencesForFallback(A.AssemblyDocument asm, Dictionary<string, A.Occurrence> target, HashSet<string> seenAsms, int depth) {
            if (asm == null || depth > 8) return;
            try {
                foreach (A.Occurrence o in asm.Occurrences) {
                    string file = null;
                    try { file = o.OccurrenceFileName; } catch { }
                    if (string.IsNullOrEmpty(file)) continue;
                    string k = NormalizeFullPath(file);
                    if (!target.ContainsKey(k)) target[k] = o;
                    bool sub = false;
                    try { sub = o.Subassembly; } catch { }
                    if (sub && seenAsms.Add(k)) {
                        try {
                            var oc = o;
                            var child = Attempt("读打开装配的子装配", () => oc.OccurrenceDocument) as A.AssemblyDocument;
                            if (child != null) WalkOpenAsmOccurrencesForFallback(child, target, seenAsms, depth + 1);
                        } catch { }
                    }
                }
            } catch { }
        }

        object FindOpenDoc(string path) {
            if (app == null || string.IsNullOrEmpty(path)) return null;
            string target = NormalizeFullPath(path);
            try {
                var docs = app.Documents;
                for (int i = 1; i <= docs.Count; i++) {
                    object d = docs.Item(i);
                    if (string.Equals(NormalizeFullPath(SafeFullName(d)), target, StringComparison.OrdinalIgnoreCase)) return d;
                }
            } catch { }
            return null;
        }

        object FindDirectOrDraftOpenDoc(string path) {
            if (app == null || string.IsNullOrEmpty(path)) return null;
            string target = NormalizeFullPath(path);
            try {
                var docs = app.Documents;
                for (int i = 1; i <= docs.Count; i++) {
                    object d = docs.Item(i);
                    if (string.Equals(NormalizeFullPath(SafeFullName(d)), target, StringComparison.OrdinalIgnoreCase)) return d;
                    var dft = d as D.DraftDocument;
                    if (dft != null) {
                        try {
                            var links = dft.ModelLinks;
                            for (int k = 1; k <= links.Count; k++) {
                                var lk = links.Item(k);
                                string lf = ""; try { lf = lk.FileName; } catch { }
                                if (string.IsNullOrEmpty(lf)) continue;
                                if (string.Equals(NormalizeFullPath(lf), target, StringComparison.OrdinalIgnoreCase)) {
                                    object md = null; try { md = lk.ModelDocument; } catch { }
                                    if (md != null) return md;
                                }
                            }
                        } catch { }
                    }
                }
            } catch { }
            return null;
        }

        void ReadDocPropsWithHost(object doc, Dictionary<string, string> custom, Dictionary<string, string> standard, ref string material, out bool hasMechanicalMaterialSlot, ref string summaryAuthor) {
            ReadDocProps(doc, custom, standard, ref material, out hasMechanicalMaterialSlot, ref summaryAuthor);
            if (string.IsNullOrEmpty(material) && app != null && doc != null) {
                try {
                    var mt = (F.MatTable)app.GetMaterialTable();
                    if (mt != null) {
                        string cur = "";
                        mt.GetCurrentMaterialName(doc, out cur);
                        cur = (cur ?? "").Trim();
                        if (cur.Length > 0) {
                            material = cur;
                            hasMechanicalMaterialSlot = true;
                        }
                    }
                } catch { }
            }
        }

        static string ReadFileMechanicalMaterial(object sets, out bool hasMechanicalMaterialProp) {
            hasMechanicalMaterialProp = false;
            try {
                int setCount = Convert.ToInt32(LateGet(sets, "Count"));
                for (int s = 0; s < setCount; s++) {
                    try {
                        object set = LateGet(sets, "Item", s);
                        string sname = Convert.ToString(LateGet(set, "Name"));
                        if (!string.Equals(sname, "MechanicalModeling", StringComparison.OrdinalIgnoreCase)) continue;
                        int count = Convert.ToInt32(LateGet(set, "Count"));
                        for (int i = 0; i < count; i++) {
                            try {
                                object p = LateGet(set, "Item", i);
                                string name = Convert.ToString(LateGet(p, "Name"));
                                if (string.Equals(name, "Material", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(name, "材料", StringComparison.Ordinal)) {
                                    hasMechanicalMaterialProp = true;
                                    return (Convert.ToString(LateGet(p, "Value")) ?? "").Trim();
                                }
                            } catch { }
                        }
                    } catch { }
                }
            } catch { }
            return "";
        }

        static void ReadFilePropsSet(object sets, string setName, Dictionary<string, string> target) {
            try {
                object set = LateGet(sets, "Item", setName);
                int count = Convert.ToInt32(LateGet(set, "Count"));
                for (int i = 0; i < count; i++) {
                    try {
                        object p = LateGet(set, "Item", i);
                        string name = Convert.ToString(LateGet(p, "Name"));
                        string val = Convert.ToString(LateGet(p, "Value"));
                        // 保留值为空字符串的已有属性（例如「补齐缺的属性」写入的空值），否则工作台重载后会误判为「文件里没有该属性」
                        if (!string.IsNullOrEmpty(name) && !target.ContainsKey(name)) target[name] = (val ?? "").Trim();
                    } catch { }
                }
            } catch { }
        }

        static string ReadFilePropSingle(object sets, string setName, string propName) {
            try {
                object set = LateGet(sets, "Item", setName);
                int count = Convert.ToInt32(LateGet(set, "Count"));
                for (int i = 0; i < count; i++) {
                    try {
                        object p = LateGet(set, "Item", i);
                        string name = Convert.ToString(LateGet(p, "Name"));
                        if (string.Equals(name, propName, StringComparison.OrdinalIgnoreCase)) {
                            return (Convert.ToString(LateGet(p, "Value")) ?? "").Trim();
                        }
                    } catch { }
                }
            } catch { }
            return "";
        }

        static void ReadDocProps(object doc, Dictionary<string, string> custom, ref string material, ref string summaryAuthor) {
            bool ignoredMm;
            ReadDocProps(doc, custom, null, ref material, out ignoredMm, ref summaryAuthor);
        }

        static void ReadDocProps(object doc, Dictionary<string, string> custom, Dictionary<string, string> standard, ref string material, out bool hasMechanicalMaterialSlot, ref string summaryAuthor) {
            hasMechanicalMaterialSlot = false;
            var sets = (F.PropertySets)doc.GetType().InvokeMember("Properties", BindingFlags.GetProperty, null, doc, null);
            for (int s = 1; s <= sets.Count; s++) {
                var set = sets.Item(s);
                string sname = ""; try { sname = set.Name; } catch { }
                if (string.Equals(sname, "Custom", StringComparison.OrdinalIgnoreCase)) {
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            string val = Convert.ToString(p.get_Value());
                            if (!string.IsNullOrEmpty(p.Name) && !custom.ContainsKey(p.Name)) custom[p.Name] = (val ?? "").Trim();
                        } catch { }
                    }
                } else if (string.Equals(sname, "MechanicalModeling", StringComparison.OrdinalIgnoreCase)) {
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            if (string.Equals(p.Name, "Material", StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, "材料", StringComparison.Ordinal)) {
                                hasMechanicalMaterialSlot = true;
                                string val = (Convert.ToString(p.get_Value()) ?? "").Trim();
                                if (val.Length > 0) material = val;
                            }
                        } catch { }
                    }
                    // 天工实测：对已打开的 .asm 调用 ApplyMaterialToDoc 后，MechanicalModeling[1].Name 在内存中会变为空串，值即为当前材料
                    if (!hasMechanicalMaterialSlot && doc is A.AssemblyDocument && set.Count >= 1) {
                        try {
                            var p1 = set.Item(1);
                            if (string.IsNullOrEmpty(p1.Name)) {
                                hasMechanicalMaterialSlot = true;
                                string val1 = (Convert.ToString(p1.get_Value()) ?? "").Trim();
                                if (val1.Length > 0) material = val1;
                            }
                        } catch { }
                    }
                } else if (string.Equals(sname, "SummaryInformation", StringComparison.OrdinalIgnoreCase)) {
                    for (int j = 1; j <= set.Count; j++) {
                        try {
                            var p = set.Item(j);
                            if (string.Equals(p.Name, "作者", StringComparison.Ordinal) || string.Equals(p.Name, "Author", StringComparison.OrdinalIgnoreCase)) {
                                string val = (Convert.ToString(p.get_Value()) ?? "").Trim();
                                if (val.Length > 0) summaryAuthor = val;
                            }
                        } catch { }
                    }
                }
            }
            if (standard != null) {
                PropCardCad.ReadDocStandardProps(doc, standard);
                string stdAuth;
                if (summaryAuthor.Length == 0 && standard.TryGetValue("作者", out stdAuth) && stdAuth.Length > 0) {
                    summaryAuthor = stdAuth;
                }
            }
        }

        static string FirstNonEmpty(Dictionary<string, string> map, params string[] keys) {
            for (int i = 0; i < keys.Length; i++) {
                string v;
                if (map.TryGetValue(keys[i], out v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return "";
        }

        static bool IsGenericUser(string name) {
            string s = (name ?? "").Trim();
            return string.Equals(s, "admin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "Administrator", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "user", StringComparison.OrdinalIgnoreCase);
        }

        static void CloseFileProperties(object sets) {
            if (sets == null) return;
            try { LateCall(sets, "Close"); } catch { }
            try { Marshal.FinalReleaseComObject(sets); } catch { }
        }

        static object LateGet(object o, string name, params object[] args) {
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args);
        }
        static void LateCall(object o, string name, params object[] args) {
            o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        }

        static string SafeFullName(object doc) {
            if (doc == null) return "";
            try { return Convert.ToString(doc.GetType().InvokeMember("FullName", BindingFlags.GetProperty, null, doc, null)); }
            catch { return ""; }
        }

        static string UnwrapMsg(Exception e) {
            if (e == null) return "";
            if (e is TargetInvocationException && e.InnerException != null) e = e.InnerException;
            return e.Message;
        }

        void Idle() {
            for (int k = 0; k < 4; k++) { try { if (app != null) app.DoIdle(); } catch { } }
        }

        T Attempt<T>(string what, Func<T> action) {
            for (int i = 0; ; i++) {
                try { return action(); }
                catch (Exception e) {
                    var ce = e as COMException ?? (e.InnerException as COMException);
                    if (ce == null) throw;
                    int hr = ce.ErrorCode;
                    bool retryable = hr == unchecked((int)0x80010001) || hr == unchecked((int)0x8001010A) || hr == unchecked((int)0x80010100);
                    if (!retryable || i >= 12) throw;
                    Idle();
                    Thread.Sleep(250);
                }
            }
        }
    }
}
