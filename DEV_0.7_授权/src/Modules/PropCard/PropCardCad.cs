using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using F = SolidEdgeFramework;
using A = SolidEdgeAssembly;
using P = SolidEdgePart;

namespace TianGongCadSuite {
    // 属性卡填写：从当前文档收集文件、读写自定义属性。
    //
    // 读写一律先走天工自带的属性组件（SolidEdge.FileProperties，PropAuto.dll，进程内）：
    // 不打开文档、不加载几何，一个文件几十毫秒。它在天工进程里运行，加密（DLP）文件照样能读写 ——
    // 同一个组件放在 Python 这类外部进程里就打不开加密文件。
    //
    // 已经在 CAD 内存里的文件（打开着的文档、装配里加载着的零件、工程图引用的模型）只写内存那份，绝不碰磁盘（真机实测）：
    //   · 先写磁盘再改内存（0.8.0 / 0.8.1 的做法）：天工发现文件"加载后已被其他用户修改"，拒绝给写权限，
    //     每个文件弹一个对话框（0.8.1 现场，写 64 个文件）；
    //   · 只写磁盘不改内存：内存里还是旧值，工程图标题栏照旧，用户之后改这个零件也会被同一个对话框拦住。
    //   所以内存里的文件一律写内存，**不替用户保存**（从插件里保存装配会弹对话框把 CAD 卡住，真机），让用户自己 Ctrl+S。
    //
    // 两边的属性集合是同一个接口类型、成员编号却不一样：.NET 的 dynamic 按接口类型缓存调用方式，
    // 在一边用过 dynamic，另一边的调用就会调错成员（0.8.1 现场：碰过内存文档之后，属性组件的 Add 全报 TargetParameterCountException）。
    // 所以属性组件一律按名字后期绑定（Late，每次现查编号），内存文档一律按接口类型调，两边都不用 dynamic。
    public sealed class PropCardCad {
        public const string SaveHint = "提示：已写进 CAD 里打开着的文件，请在 CAD 里保存";
        const string IntelligentToolAddInGuid = "{B4EC3F0C-E110-4578-84B5-4DF733BD79D4}";
        readonly F.Application app;
        object root;   // 收集时的当前文档（装配 / 工程图 / 零件），写入时用来找已加载的文档
        Dictionary<string, object> opened;   // 文件路径 → CAD 里打开着的文档（Documents + 工程图 ModelLinks）；每次写会话重建
        HashSet<string> directOpenPaths;     // 直接在 app.Documents 顶层打开的文档路径（用于区分用户显式只读打开 vs 装配子件默认 COM ReadOnly=true）
        // 文件路径 → 装配里引用它的第一个实例。收集时顺手记下（只读文件名，便宜）；
        // 写到哪个文件才取它的 OccurrenceDocument —— 一次把全部实例的文档取一遍，105 个零件的装配要 9 秒（真机）
        readonly Dictionary<string, A.Occurrence> occurrences = new Dictionary<string, A.Occurrence>(StringComparer.OrdinalIgnoreCase);
        // 扫描 CAD 里所有已打开装配/装配图间接加载着的实例（弥补「扫描文件夹 / 添加文件」时 root 为空导致误写磁盘）
        Dictionary<string, A.Occurrence> openAsmOccurrences;
        int writeSessionDepth;
        F.AddIn activeSuspendedHostAddIn;
        object sessionOrigActiveDoc;
        bool sessionOrigActiveCaptured;
        bool sessionNeedsFocusRestore;
        bool sessionAlertsChanged;
        bool sessionOldAlerts = true;
        bool sessionScreenChanged;
        bool sessionOldScreen = true;
        readonly HashSet<string> sessionWrittenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<KeyValuePair<string, string>> cachedMaterialCatalog;

        public PropCardCad(F.Application application){ app = application; }

        // ---------- 收集 ----------

        // 当前文档涉及的文件：装配 = 自己 + 全部零件和子装配（逐层，去重）；工程图 = 它引用的模型；零件 = 自己。
        // 收集时读不出来、只好跳过的子装配（文件名）：窗口里要说出来，不然用户以为全收齐了
        public readonly List<string> skippedSubs = new List<string>();
        public List<string> Collect(out string source){
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            source = "没有打开的文档";
            object doc = null;
            try { doc = app.ActiveDocument; } catch { }
            root = doc;
            rootPath = doc == null ? "" : FullName(doc);
            opened = null;
            directOpenPaths = null;
            openAsmOccurrences = null;
            occurrences.Clear(); skippedSubs.Clear();
            if (doc == null) return list;
            var assembly = doc as A.AssemblyDocument;
            if (assembly != null) {
                Add(list, seen, FullName(assembly));
                Walk(assembly, list, seen);
                source = "装配「" + Path.GetFileName(FullName(assembly)) + "」及其全部零件";
                return list;
            }
            // 工程图：ModelLinks 里是它引用的零件 / 装配
            if (doc is SolidEdgeDraft.DraftDocument) {
                bool anyAssembly = false;
                try {
                    var links = ((SolidEdgeDraft.DraftDocument)doc).ModelLinks;
                    for (int i = 1; i <= links.Count; i++) {
                        var link = links.Item(i);
                        string file = ""; try { file = link.FileName; } catch { }
                        Add(list, seen, file);
                        // 装配图：原来只列出装配文件本身一行，明细栏里的零件一个都不在表里。装配往下展开（同「载入装配」）
                        A.AssemblyDocument asm = null;
                        try { asm = link.ModelDocument as A.AssemblyDocument; } catch { }
                        if (asm != null) { anyAssembly = true; try { Walk(asm, list, seen); } catch (Exception e) { Log.Write("PropCardDraftAsm " + file, e); } }
                    }
                } catch (Exception e) { Log.Write("PropCardCollect", e); }
                source = "工程图「" + Path.GetFileName(FullName(doc)) + "」引用的模型" + (anyAssembly ? "（含装配里的全部零件）" : "");
                return list;
            }
            Add(list, seen, FullName(doc));
            source = "当前文件「" + Path.GetFileName(FullName(doc)) + "」";
            return list;
        }

        void Walk(A.AssemblyDocument assembly, List<string> list, HashSet<string> seen){
            foreach (A.Occurrence o in assembly.Occurrences) {
                string file = null;
                try { file = o.OccurrenceFileName; } catch { }
                if (string.IsNullOrEmpty(file)) continue;
                bool first = Add(list, seen, file);
                if (first) occurrences[Key(file)] = o;
                bool sub = false;
                try { sub = o.Subassembly; } catch { }
                // 子装配只展开一次（同一个子装配用了好几次，零件已经收过了）
                if (sub && first) {
                    // 天工正忙（0x8001010A，大装配刚打开、还在加载）时原来直接跳过这个子装配，里面的零件一声不响地不在表里（10-23 日志两次）：等一下重试
                    try { var oc = o; var child = AutoHoleWriter.Attempt("读子装配", () => oc.OccurrenceDocument) as A.AssemblyDocument; if (child != null) Walk(child, list, seen); }
                    catch (Exception e) { Log.Write("PropCardWalk " + file, e); skippedSubs.Add(System.IO.Path.GetFileName(file)); }
                }
            }
        }

        // 收集时的那个文档还活着吗（窗口开着时用户关掉又打开了装配、天工重新加载过）：
        // 死了的话记下的"哪些文件在内存里"全作废，写入会退回写磁盘 —— 而这些文件现在又被新打开的装配加载着，
        // 正是 0.8.1 的「加载后已被其他用户修改」对话框。没有收集过文档（只「添加文件」）算活着
        string rootPath = "";
        // 写之前调：每次写会话都先失效已打开文档缓存（防止窗口开着期间用户新打开/重开了文件导致漏判）；
        // 文档死了但用户又把同一个文件打开着（关掉重开过）→ 按新打开的那份重新记一遍"哪些文件在内存里"，表里的修改不动；
        // 当前文档换成了别的文件 → 返回 false，让用户先切回去
        public bool Rebind(){
            InvalidateOpenCache();
            if (RootAlive()) return true;
            object doc = null;
            try { doc = app.ActiveDocument; } catch { }
            if (doc == null || !string.Equals(FullName(doc), rootPath, StringComparison.OrdinalIgnoreCase)) return false;
            string ignored;
            Collect(out ignored);
            return true;
        }
        public void InvalidateOpenCache(){
            opened = null;
            directOpenPaths = null;
            openAsmOccurrences = null;
        }
        public string RootName { get { return Path.GetFileName(rootPath); } }
        public bool RootAlive(){
            if (root == null) return true;
            try { var n = Convert.ToString(root.GetType().InvokeMember("FullName", BindingFlags.GetProperty, null, root, null)); return true; }
            catch { return false; }
        }

        public void ResetContext(){
            root = null;
            rootPath = "";
            opened = null;
            directOpenPaths = null;
            openAsmOccurrences = null;
            occurrences.Clear();
            skippedSubs.Clear();
        }

        public void RefreshActiveContext(){
            ResetContext();
            if (app == null) return;
            try {
                if (app.ActiveDocument != null) {
                    string ignored;
                    Collect(out ignored);
                }
            } catch { }
        }

        static bool Add(List<string> list, HashSet<string> seen, string file){
            if (string.IsNullOrEmpty(file) || !seen.Add(file)) return false;
            list.Add(file);
            return true;
        }

        static string FullName(object doc){
            if (doc == null) return "";
            try { return Convert.ToString(doc.GetType().InvokeMember("FullName", BindingFlags.GetProperty, null, doc, null)) ?? ""; }
            catch { return ""; }
        }

        // ---------- 读 ----------

        public PropCardRow Read(string path){
            var row = new PropCardRow { Path = path };
            // 已直接打开在 CAD 顶层文档列表（或工程图 ModelLinks）里的文件优先读内存那份，避免读到未 Ctrl+S 存盘的旧磁盘值；
            // 装配子件不提前取 OccurrenceDocument（105 个零件会耗 9 秒），仅在磁盘属性组件读不了时再退回内存文档。
            object topDoc = FindDirectOpenedDocument(path);
            if (topDoc != null && TryReadDocIntoRow(topDoc, row)) return row;

            object sets = null;
            try {
                sets = NewFileProperties();
                Late.Call(sets, "Open", path, true);
                object custom = Late.Get(sets, "Item", "Custom");
                foreach (var pair in FileNames(custom)) row.Original[pair.Key] = Convert.ToString(Late.Get(Late.Get(custom, "Item", pair.Value), "Value")) ?? "";
                ReadFileStandardProps(sets, row.StandardOriginal);
                bool hasMmProp;
                row.Material = ReadFileMaterialFromSets(sets, out hasMmProp);
                if (!hasMmProp && string.IsNullOrEmpty(row.Material)) {
                    row.Material = FindCustomMaterialValue(row.Original);
                }
            } catch (Exception e) {
                // 读不了文件（打开着的加密文件就读不了）：退回已打开的文档（含 Custom 与 Material）
                var doc = LoadedDocument(path);
                // 原来显示"读不了：调用的目标发生了异常"（后期绑定的外层异常），10-23 现场 3 个文件其实是装配引用的文件已经不在了（STG_E_FILENOTFOUND）
                if (doc == null) {
                    bool missing = false; try { missing = !File.Exists(path); } catch { }
                    row.Problem = missing ? "文件不在了（装配里引用的这个文件被移走、改名或删了）：" + path : "读不了：" + Message(e);
                    Log.Write("PropCardRead " + path, e);
                }
                else {
                    try {
                        ReadDocIntoRow(doc, row);
                    } catch (Exception e2) { row.Problem = "读不了：" + e2.Message; Log.Write("PropCardReadDoc " + path, e2); }
                }
            } finally { Close(sets); }
            return row;
        }

        bool TryReadDocIntoRow(object doc, PropCardRow row){
            try {
                ReadDocIntoRow(doc, row);
                return true;
            } catch {
                row.Original.Clear();
                row.StandardOriginal.Clear();
                row.Material = "";
                return false;
            }
        }

        void ReadDocIntoRow(object doc, PropCardRow row){
            Attempt("读内存文档属性", () => {
                row.Original.Clear();
                row.StandardOriginal.Clear();
                var custom = DocCustom(doc);
                foreach (var pair in DocNames(custom)) row.Original[pair.Key] = Convert.ToString(custom.Item(pair.Value).get_Value()) ?? "";
                ReadDocStandardProps(doc, row.StandardOriginal);
                bool hasMmProp;
                string mat = DocMaterial(doc, out hasMmProp);
                if (!hasMmProp && string.IsNullOrEmpty(mat)) {
                    mat = FindCustomMaterialValue(row.Original);
                }
                row.Material = mat;
                return true;
            });
        }

        internal static void ReadDocStandardProps(object doc, Dictionary<string, string> target){
            if (doc == null || target == null) return;
            target.Clear();
            var sets = DocPropertySets(doc);
            var setCache = new Dictionary<string, F.Properties>(StringComparer.OrdinalIgnoreCase);
            for (int s = 1; s <= sets.Count; s++) {
                try {
                    var set = sets.Item(s);
                    string sname = set.Name ?? "";
                    if (sname.Length > 0 && !setCache.ContainsKey(sname)) setCache[sname] = set;
                } catch { }
            }
            for (int i = 0; i < PropCardStandardProps.All.Length; i++) {
                var spec = PropCardStandardProps.All[i];
                F.Properties set;
                if (!setCache.TryGetValue(spec.SetName, out set) || set == null) continue;
                int idx = FindDocStandardPropIndex(set, spec);
                if (idx >= 1) {
                    string val = "";
                    try { val = PropCardRow.Clean(Convert.ToString(set.Item(idx).get_Value())); } catch { }
                    target[spec.CanonicalKey] = val;
                }
            }
        }

        internal static void ReadFileStandardProps(object sets, Dictionary<string, string> target){
            if (sets == null || target == null) return;
            target.Clear();
            var setCache = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            int setCount = 0;
            try { setCount = Convert.ToInt32(Late.Get(sets, "Count")); } catch { return; }
            for (int s = 0; s < setCount; s++) {
                try {
                    object set = Late.Get(sets, "Item", s);
                    string sname = Convert.ToString(Late.Get(set, "Name")) ?? "";
                    if (sname.Length > 0 && !setCache.ContainsKey(sname)) setCache[sname] = set;
                } catch { }
            }
            for (int i = 0; i < PropCardStandardProps.All.Length; i++) {
                var spec = PropCardStandardProps.All[i];
                object set;
                if (!setCache.TryGetValue(spec.SetName, out set) || set == null) continue;
                int idx = FindFileStandardPropIndex(set, spec);
                if (idx >= 0) {
                    string val = "";
                    try { val = PropCardRow.Clean(Convert.ToString(Late.Get(Late.Get(set, "Item", idx), "Value"))); } catch { }
                    target[spec.CanonicalKey] = val;
                }
            }
        }

        static int FindDocStandardPropIndex(F.Properties set, StandardPropSpec spec){
            if (set == null || spec == null) return -1;
            int count = 0;
            try { count = set.Count; } catch { return -1; }
            for (int j = 1; j <= count; j++) {
                try {
                    if (MatchesStandardSpec(set.Item(j).Name, spec)) return j;
                } catch { }
            }
            return -1;
        }

        static int FindFileStandardPropIndex(object set, StandardPropSpec spec){
            if (set == null || spec == null) return -1;
            int count = 0;
            try { count = Convert.ToInt32(Late.Get(set, "Count")); } catch { return -1; }
            for (int j = 0; j < count; j++) {
                try {
                    string name = Convert.ToString(Late.Get(Late.Get(set, "Item", j), "Name"));
                    if (MatchesStandardSpec(name, spec)) return j;
                } catch { }
            }
            return -1;
        }

        static bool MatchesStandardSpec(string propName, StandardPropSpec spec){
            if (string.IsNullOrEmpty(propName) || spec == null) return false;
            if (string.Equals(propName, spec.CanonicalKey, StringComparison.OrdinalIgnoreCase)) return true;
            for (int i = 0; i < spec.ComNames.Length; i++) {
                if (string.Equals(propName, spec.ComNames[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static bool IsCustomMaterialKey(string key){
            return string.Equals(key, "材料", StringComparison.Ordinal)
                || string.Equals(key, "Material", StringComparison.OrdinalIgnoreCase);
        }

        static string FindCustomMaterialValue(IDictionary<string, string> custom){
            if (custom == null || custom.Count == 0) return "";
            string fallback = "";
            foreach (var kv in custom) {
                if (string.Equals(kv.Key, "材料", StringComparison.Ordinal)) {
                    string v = PropCardRow.Clean(kv.Value);
                    if (v.Length > 0) return v;
                } else if (fallback.Length == 0 && string.Equals(kv.Key, "Material", StringComparison.OrdinalIgnoreCase)) {
                    string v = PropCardRow.Clean(kv.Value);
                    if (v.Length > 0) fallback = v;
                }
            }
            return fallback;
        }

        // 下标起点写死，绝不"试一下"：属性组件的集合从 0 数；文档的 Properties 从 1 数，
        // 而且在文档集合上取越界的下标（Item(0)）不是报错，是 FWKAUTO.DLL 里直接访问冲突、天工整个崩掉
        // （0.8.0 现场：打开加密零件点本命令就崩，.NET 拦不住这种异常）。按名字取不存在的属性也不碰，先列出已有的名字。
        // 返回 名字 → 下标（重名取第一个）
        static Dictionary<string, int> FileNames(object custom){
            var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int count = Convert.ToInt32(Late.Get(custom, "Count"));
            for (int i = 0; i < count; i++) {
                try { Index(at, Convert.ToString(Late.Get(Late.Get(custom, "Item", i), "Name")), i); } catch { }
            }
            return at;
        }
        static Dictionary<string, int> DocNames(F.Properties custom){
            var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int count = custom.Count;
            for (int i = 1; i <= count; i++) {
                try { Index(at, custom.Item(i).Name, i); } catch { }
            }
            return at;
        }
        static void Index(Dictionary<string, int> at, string name, int index){ if (!string.IsNullOrEmpty(name) && !at.ContainsKey(name)) at[name] = index; }

        // ---------- 天工内置属性卡配置（IntelligentTool\Property.xml） ----------

        static readonly object hostFieldsLock = new object();
        static List<string> cachedHostPropCardFields;

        // 读取天工内置「属性卡」面板启用的字段名（如 零件名 / 图号 / 数量 / 表面处理 / 优先等级 / 批次 等），
        // 供工作台写入核心属性时自动同步到属性卡实际读取的键名。找不到或读取失败返回空表，绝不抛异常。
        public static List<string> LoadHostPropertyCardFields(){
            lock (hostFieldsLock) {
                if (cachedHostPropCardFields != null) return new List<string>(cachedHostPropCardFields);
                var result = new List<string>();
                try {
                    string path = FindHostPropertyXmlPath();
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) {
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var sr = new StreamReader(fs, Encoding.UTF8, true)) {
                            result = PropCardFields.ParsePropertyXml(sr.ReadToEnd());
                        }
                    }
                } catch (Exception e) {
                    Log.Write("PropCardHostXml", e);
                }
                cachedHostPropCardFields = result;
                return new List<string>(result);
            }
        }

        static string FindHostPropertyXmlPath(){
            var candidates = new List<string>();
            try {
                string procDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
                if (!string.IsNullOrEmpty(procDir)) {
                    candidates.Add(Path.Combine(procDir, "IntelligentTool", "Property.xml"));
                }
            } catch { }
            // 若在外部进程（非 TianGong.exe 进程内）调用，优先匹配当前正在运行的天工进程目录，避免多版本共存时（如 2025 与 2027）误读未运行版本
            try {
                var procs = Process.GetProcessesByName("TianGong");
                for (int i = 0; i < procs.Length; i++) {
                    try {
                        string dir = Path.GetDirectoryName(procs[i].MainModule.FileName);
                        if (!string.IsNullOrEmpty(dir)) {
                            candidates.Add(Path.Combine(dir, "IntelligentTool", "Property.xml"));
                        }
                    } catch { }
                    finally { try { procs[i].Dispose(); } catch { } }
                }
            } catch { }
            foreach (var pf in new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            }) {
                if (string.IsNullOrEmpty(pf)) continue;
                string nds = Path.Combine(pf, "NDS");
                if (!Directory.Exists(nds)) continue;
                try {
                    var dirs = Directory.GetDirectories(nds, "TianGong*");
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = dirs.Length - 1; i >= 0; i--) {
                        candidates.Add(Path.Combine(dirs[i], "Program", "IntelligentTool", "Property.xml"));
                    }
                } catch { }
            }
            for (int i = 0; i < candidates.Count; i++) {
                try { if (File.Exists(candidates[i])) return candidates[i]; } catch { }
            }
            return "";
        }

        public bool TryReadDirectOpenDoc(string path, out PropCardRow row){
            row = null;
            if (app == null || string.IsNullOrEmpty(path)) return false;
            object topDoc = FindDirectOpenedDocument(path);
            if (topDoc == null) return false;
            var fresh = new PropCardRow { Path = path };
            if (!TryReadDocIntoRow(topDoc, fresh)) return false;
            row = fresh;
            return true;
        }

        // 批量写属性会话：天工内置「智能工具（IntelligentTool）」的属性卡面板会缓存打开文档的旧界面值，
        // 并在文档 BeforeSave 时把旧缓存写回 Custom 属性覆盖插件刚写入的值。
        // 整批只在首尾断开/重连一次 IntelligentTool、仅抑制一次屏幕刷新与弹窗，并在会话结束时统一恢复原活动文档焦点：
        //   1. 写入与静默保存期间不会触发属性卡的旧缓存覆盖或反复闪断/重连与闪烁；
        //   2. 写入完成后重连 IntelligentTool，让天工右侧「属性卡」面板立即按新属性重建并刷新显示；
        //   3. 空批次（未实际触发写文档）完全不碰 IntelligentTool 与屏幕刷新。
        public IDisposable BeginWriteSession(IEnumerable<string> targetPaths){
            writeSessionDepth++;
            if (writeSessionDepth > 1 || app == null) {
                return new WriteSessionScope(this);
            }
            sessionOrigActiveDoc = TryGetActiveDocument();
            sessionOrigActiveCaptured = true;
            sessionNeedsFocusRestore = false;
            bool anyLoaded = false;
            if (targetPaths != null) {
                foreach (string p in targetPaths) {
                    if (!string.IsNullOrEmpty(p) && LoadedDocument(p) != null) {
                        anyLoaded = true;
                        break;
                    }
                }
            }
            if (anyLoaded && activeSuspendedHostAddIn == null) {
                activeSuspendedHostAddIn = TryDisconnectHostPropertyCard();
            }
            return new WriteSessionScope(this);
        }

        IDisposable BeginWriteSessionForOpenDoc(){
            writeSessionDepth++;
            if (app != null) {
                if (!sessionOrigActiveCaptured) {
                    sessionOrigActiveDoc = TryGetActiveDocument();
                    sessionOrigActiveCaptured = true;
                }
                if (activeSuspendedHostAddIn == null) {
                    activeSuspendedHostAddIn = TryDisconnectHostPropertyCard();
                }
            }
            return new WriteSessionScope(this);
        }

        void EnsureSessionAlertsSuppressed(){
            if (app == null || sessionAlertsChanged) return;
            try { sessionOldAlerts = app.DisplayAlerts; app.DisplayAlerts = false; sessionAlertsChanged = true; } catch { }
        }

        void EnsureSessionUiSuppressed(){
            EnsureSessionAlertsSuppressed();
            if (app == null || sessionScreenChanged) return;
            try { sessionOldScreen = app.ScreenUpdating; app.ScreenUpdating = false; sessionScreenChanged = true; } catch { }
        }

        object TryGetActiveDocument(){
            if (app == null) return null;
            try { return app.ActiveDocument; } catch { return null; }
        }

        void TryActivateDoc(object doc){
            if (app == null || doc == null) return;
            try {
                object cur = TryGetActiveDocument();
                string wantName = FullName(doc);
                if (cur != null && wantName.Length > 0
                    && string.Equals(FullName(cur), wantName, StringComparison.OrdinalIgnoreCase)) {
                    return;
                }
                Attempt("恢复原活动文档焦点", () => { ((F.SolidEdgeDocument)doc).Activate(); return true; });
                Idle();
            } catch (Exception e) {
                Log.Write("PropCardRestoreFocus", e);
            }
        }

        F.AddIn TryDisconnectHostPropertyCard(){
            if (app == null) return null;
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
                if (target == null) return null;
                bool connected = false;
                try { connected = target.Connect; } catch { }
                if (!connected) return null;
                Attempt("暂停天工内置属性卡缓存", () => {
                    target.Connect = false;
                    return true;
                });
                Idle();
                return target;
            } catch (Exception e) {
                Log.Write("PropCardSuspendHost", e);
                return null;
            }
        }

        void RestoreHostPropertyCard(F.AddIn addIn){
            if (addIn == null) return;
            try {
                Attempt("重连天工内置属性卡以刷新界面", () => {
                    addIn.Connect = true;
                    return true;
                });
                Idle();
                TriggerActiveDocumentChangeForHostCard();
            } catch (Exception e) {
                Log.Write("PropCardRestoreHost", e);
            }
        }

        // IntelligentTool 仅在 AfterActiveDocumentChange / AfterDocumentOpen 时为文档创建右侧「属性卡」面板。
        // 重连 IntelligentTool 后若当前只开着一个文档，需要触发一次激活文档切换（多文档切一下再切回；单文档闪开闪关一个空白零件），
        // 让当前打开文档立即重建全新的「属性卡」并展示刚写入的新属性。
        void TriggerActiveDocumentChangeForHostCard(){
            if (app == null) return;
            object origActive = null;
            try { origActive = app.ActiveDocument; } catch { }
            if (origActive == null || SafeBoolProp(origActive, "InPlaceActivated")) return;
            string origName = FullName(origActive);

            bool oldAlerts = true, alertsChanged = false;
            bool oldScreen = true, screenChanged = false;
            try {
                try { oldAlerts = app.DisplayAlerts; app.DisplayAlerts = false; alertsChanged = true; } catch { }
                try { oldScreen = app.ScreenUpdating; app.ScreenUpdating = false; screenChanged = true; } catch { }

                object other = null;
                try {
                    var docs = app.Documents;
                    for (int i = 1; i <= docs.Count; i++) {
                        object d = docs.Item(i);
                        if (d != null && !string.Equals(FullName(d), origName, StringComparison.OrdinalIgnoreCase) && HasDocumentWindow(d)) {
                            other = d;
                            break;
                        }
                    }
                } catch { }

                if (other != null) {
                    Attempt("切换文档以刷新属性卡", () => { ((F.SolidEdgeDocument)other).Activate(); return true; });
                    Idle();
                    Attempt("切回原活动文档以重建属性卡", () => { ((F.SolidEdgeDocument)origActive).Activate(); return true; });
                    Idle();
                } else {
                    object tmpDoc = null;
                    try {
                        tmpDoc = Attempt("新建临时空白文档以触发属性卡重建", () => app.Documents.Add("SolidEdge.PartDocument"));
                        Idle();
                    } finally {
                        if (tmpDoc != null) {
                            try { Attempt("关闭临时空白文档", () => { ((F.SolidEdgeDocument)tmpDoc).Close(false); return true; }); } catch { }
                            Idle();
                        }
                    }
                    try { Attempt("恢复激活原文档", () => { ((F.SolidEdgeDocument)origActive).Activate(); return true; }); } catch { }
                    Idle();
                }
            } catch (Exception e) {
                Log.Write("PropCardRefreshHostUi", e);
            } finally {
                if (screenChanged) { try { app.ScreenUpdating = oldScreen; } catch { } }
                if (alertsChanged) { try { app.DisplayAlerts = oldAlerts; } catch { } }
            }
        }

        static bool HasDocumentWindow(object doc){
            if (doc == null) return false;
            try {
                object wins = doc.GetType().InvokeMember("Windows", BindingFlags.GetProperty, null, doc, null);
                if (wins == null) return false;
                return Convert.ToInt32(wins.GetType().InvokeMember("Count", BindingFlags.GetProperty, null, wins, null)) > 0;
            } catch { return false; }
        }

        void Idle(){
            for (int k = 0; k < 4; k++) {
                try { if (app != null) app.DoIdle(); } catch { }
            }
        }

        sealed class WriteSessionScope : IDisposable {
            readonly PropCardCad owner;
            bool disposed;
            public WriteSessionScope(PropCardCad owner){
                this.owner = owner;
            }
            public void Dispose(){
                if (disposed) return;
                disposed = true;
                F.AddIn toRestore = null;
                object origDoc = null;
                bool restoreFocus = false;
                bool restoreAlerts = false, oldAlerts = true;
                bool restoreScreen = false, oldScreen = true;
                HashSet<string> writtenPaths = null;
                if (owner.writeSessionDepth > 0) owner.writeSessionDepth--;
                if (owner.writeSessionDepth == 0) {
                    toRestore = owner.activeSuspendedHostAddIn;
                    origDoc = owner.sessionOrigActiveDoc;
                    restoreFocus = owner.sessionNeedsFocusRestore;
                    restoreAlerts = owner.sessionAlertsChanged;
                    oldAlerts = owner.sessionOldAlerts;
                    restoreScreen = owner.sessionScreenChanged;
                    oldScreen = owner.sessionOldScreen;
                    if (owner.sessionWrittenPaths.Count > 0) {
                        writtenPaths = new HashSet<string>(owner.sessionWrittenPaths, StringComparer.OrdinalIgnoreCase);
                        owner.sessionWrittenPaths.Clear();
                    }
                    owner.activeSuspendedHostAddIn = null;
                    owner.sessionOrigActiveDoc = null;
                    owner.sessionOrigActiveCaptured = false;
                    owner.sessionNeedsFocusRestore = false;
                    owner.sessionAlertsChanged = false;
                    owner.sessionOldAlerts = true;
                    owner.sessionScreenChanged = false;
                    owner.sessionOldScreen = true;
                }
                if (restoreFocus) {
                    owner.InvalidateOpenCache();
                    if (origDoc != null && IsDocAlive(origDoc)) {
                        owner.TryActivateDoc(origDoc);
                    }
                }
                if (writtenPaths != null) {
                    owner.RefreshOpenDraftsReferencing(writtenPaths);
                }
                if (restoreScreen && owner.app != null) { try { owner.app.ScreenUpdating = oldScreen; } catch { } }
                if (restoreAlerts && owner.app != null) { try { owner.app.DisplayAlerts = oldAlerts; } catch { } }
                if (toRestore != null) owner.RestoreHostPropertyCard(toRestore);
            }
        }

        // ---------- 天工材料库索引与名称查询 ----------

        // 读取天工材料库中所有可用材料名（SK 企业材料库优先排前），供工作台材料列联想补全与精确套用材料库（自动同步密度与面样式）。
        public List<string> LoadHostMaterialNames(){
            var catalog = GetMaterialCatalog();
            var list = new List<string>(catalog.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < catalog.Count; i++) {
                string clean = PropCardRow.Clean(catalog[i].Value);
                if (clean.Length > 0 && seen.Add(clean)) list.Add(clean);
            }
            return list;
        }

        List<KeyValuePair<string, string>> GetMaterialCatalog(){
            if (cachedMaterialCatalog != null) return cachedMaterialCatalog;
            var result = new List<KeyValuePair<string, string>>();
            if (app == null) {
                cachedMaterialCatalog = result;
                return result;
            }
            bool ok = false;
            try {
                var mt = Attempt("获取天工材料表", () => (F.MatTable)app.GetMaterialTable());
                if (mt == null) return result;
                object libsObj = null;
                int nLibs = 0;
                Attempt("读取材料库列表", () => { mt.GetMaterialLibraryList(out libsObj, out nLibs); return true; });
                var libNames = new List<string>();
                var libArr = libsObj as Array;
                if (libArr != null) {
                    for (int i = 0; i < libArr.Length; i++) {
                        string ln = Convert.ToString(libArr.GetValue(i)) ?? "";
                        if (ln.Length > 0) libNames.Add(ln);
                    }
                }
                // 企业定制库（SK）优先于国标库（GB），再是其他默认库，确保同名材料套用企业密度与样式
                libNames.Sort((a, b) => MaterialLibraryRank(a).CompareTo(MaterialLibraryRank(b)));
                for (int i = 0; i < libNames.Count; i++) {
                    string lib = libNames[i];
                    try {
                        int nMats = 0;
                        object matsObj = null;
                        Attempt("读取材料库条目", () => { mt.GetMaterialListFromLibrary(lib, out nMats, out matsObj); return true; });
                        var arr = matsObj as Array;
                        if (arr == null) continue;
                        for (int m = 0; m < arr.Length; m++) {
                            string mn = Convert.ToString(arr.GetValue(m)) ?? "";
                            if (mn.Trim().Length > 0) result.Add(new KeyValuePair<string, string>(lib, mn));
                        }
                    } catch (Exception exLib) {
                        Log.Write("PropCardMatLib " + lib, exLib);
                    }
                }
                ok = result.Count > 0;
            } catch (Exception e) {
                Log.Write("PropCardMatCatalog", e);
            }
            // 仅在真正读到材料库条目后缓存，避免 CAD 瞬时忙/初始化期间把空表永久缓存导致整次会话退化为无材料库模式
            if (ok) cachedMaterialCatalog = result;
            return result;
        }

        static int MaterialLibraryRank(string libName){
            string s = (libName ?? "").Trim();
            if (string.Equals(s, "SK", StringComparison.OrdinalIgnoreCase)) return 0;
            if (s.IndexOf("SK", StringComparison.OrdinalIgnoreCase) >= 0) return 1;
            if (s.IndexOf("GB", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
            if (string.Equals(s, "Materials", StringComparison.OrdinalIgnoreCase)) return 3;
            return 4;
        }

        bool TryResolveLibraryMaterial(string wanted, out string libName, out string exactMatName){
            return PropCardFields.TryMatchMaterialCatalog(wanted, GetMaterialCatalog(), out libName, out exactMatName);
        }

        // ---------- 写 ----------

        // 返回空串 = 写好并已存盘；SaveHint = 写进了 CAD 内存里的文档（如工程图或只读文档，要用户自己保存）；其他 = 失败原因
        public string Write(PropCardRow row, List<KeyValuePair<string, string>> writes){
            ICollection<string> overwrite = row != null && row.Edited != null
                ? (ICollection<string>)new HashSet<string>(row.Edited.Keys, StringComparer.OrdinalIgnoreCase)
                : null;
            return Write(row, writes, overwrite);
        }

        public string Write(PropCardRow row, List<KeyValuePair<string, string>> writes, ICollection<string> overwriteKeys){
            string ignoredMat;
            return Write(row, writes, overwriteKeys, false, null, out ignoredMat);
        }

        public string Write(
            PropCardRow row,
            List<KeyValuePair<string, string>> writes,
            ICollection<string> overwriteKeys,
            bool writeMaterial,
            string materialValue,
            out string actualMaterial){
            actualMaterial = row != null ? (row.Material ?? "") : "";
            bool hasCustomWrites = writes != null && writes.Count > 0;
            if (!hasCustomWrites && !writeMaterial) return "";
            if (row == null || string.IsNullOrEmpty(row.Path)) return "文件路径为空，无法写入属性。";
            var ow = NormalizeOverwriteSet(overwriteKeys);
            string expectedMat = writeMaterial ? PropCardRow.Clean(materialValue) : "";
            var effectiveWrites = hasCustomWrites ? new List<KeyValuePair<string, string>>(writes) : new List<KeyValuePair<string, string>>();

            bool isDirectTopDoc;
            object doc = LoadedDocument(row.Path, out isDirectTopDoc);
            if (doc != null) {
                using (BeginWriteSessionForOpenDoc()) {
                    try {
                        string appliedMat = expectedMat;
                        if (writeMaterial) {
                            appliedMat = WriteDocMaterial(doc, expectedMat);
                            SyncMaterialMirrorWrites(effectiveWrites, appliedMat);
                        }
                        List<KeyValuePair<string, string>> customWrites = null;
                        HashSet<string> customOw = ow;
                        List<StandardPropWrite> stdWrites = null;
                        if (effectiveWrites.Count > 0) {
                            ApplyDocPropertyWrites(doc, effectiveWrites, ow, out customWrites, out customOw, out stdWrites);
                        }
                        // 写后回读核验：确认所有改动字段（含标准 OLE 属性）与材料均已真正写入内存文档，防止静默丢值
                        if (effectiveWrites.Count > 0) VerifyDocAllWritten(doc, customWrites, customOw, stdWrites);
                        if (writeMaterial) VerifyDocMaterialWritten(doc, appliedMat);
                        // 已打开的零件 / 钣金 / 装配（含框架焊接件与装配子件）直接静默 Save 落盘，彻底解决“提示回天工保存但保存后属性卡未写入”；
                        // 工程图本体不自动 Save（存在标题栏日期域刷新问题），用户显式只读打开的顶层文档或原位编辑中的文档也不强行保存，仍返回 SaveHint 提醒用户保存。
                        if (TryAutoSaveOpenDoc(doc, row.Path, isDirectTopDoc)) {
                            // 保存后再回读核验一次，确保 Save 过程没有任何宿主回调将属性或材料回滚为旧值
                            if (effectiveWrites.Count > 0) VerifyDocAllWritten(doc, customWrites, customOw, stdWrites);
                            if (writeMaterial) VerifyDocMaterialWritten(doc, appliedMat);
                            MarkPathWritten(row.Path);
                            actualMaterial = appliedMat;
                            return "";
                        }
                        // 未能自动落盘退回 SaveHint 前仍复核一次内存文档状态，防止降级流程丢失已写入的内存改动
                        if (effectiveWrites.Count > 0) VerifyDocAllWritten(doc, customWrites, customOw, stdWrites);
                        if (writeMaterial) VerifyDocMaterialWritten(doc, appliedMat);
                        MarkPathWritten(row.Path);
                        actualMaterial = appliedMat;
                        return SaveHint;
                    } catch (Exception e) {
                        // 文件已在 CAD 内存里加载：写内存失败时绝不穿透写磁盘，否则会触发天工「加载后已被其他用户修改」弹窗或造成磁盘与内存撕裂
                        Log.Write("PropCardWriteDoc " + row.Path, e);
                        return "文件已在天工中打开，写不进内存文档（未改写磁盘以免冲突）：" + Message(e);
                    }
                }
            }

            try {
                if (!File.Exists(row.Path)) return "文件不存在：" + row.Path;
                if ((File.GetAttributes(row.Path) & FileAttributes.ReadOnly) != 0) {
                    return "文件是只读的，无法写入属性（请先取消文件只读属性）";
                }

                // 天工 2025 实测：
                //   1. 任何曾被天工保存过自定义属性的文件（.par / .psm / SK装配.asm / GB 公制装配.asm），
                //      天工会在文档内部流保存属性副本；仅用 SolidEdge.FileProperties 写盘只改 OLE 属性集，
                //      在天工重开文件时会把全部 Custom 修改（含修改已有键与新增键）、非库材料与材料清空静默回滚；
                //   2. MatTable.ApplyMaterialToFile 内部按文档旧内部流重存文件，不仅会把此前 FileProperties 刚写的 Custom
                //      覆盖回旧值，还会导致已存盘 .par / .asm 的 OLE FileProperties 损坏（DISP_E_BADINDEX / MechanicalModeling 丢失）。
                // 因此只要连着天工宿主（app != null），所有未打开磁盘文件的属性/材料写入一律经天工静默临时打开 →
                // 写材料、标准 OLE 属性与 Custom 属性 → Save + !Dirty 核验 → Close(false) 落盘，同时保持 %TSD-Header-###% 透明加密头不变；
                // 整批写入在 BeginWriteSession 内仅断开/重连一次 IntelligentTool、仅抑制一次屏幕刷新并统一恢复活动文档焦点。
                if (app != null) {
                    string appliedMat = WriteClosedFileViaTempOpen(row.Path, effectiveWrites, ow, writeMaterial, expectedMat);
                    MarkPathWritten(row.Path);
                    actualMaterial = writeMaterial ? appliedMat : (row.Material ?? "");
                    return "";
                }

                // 无天工宿主（纯离线环境）：退回 FileProperties 写入并核验
                List<KeyValuePair<string, string>> offCustom;
                HashSet<string> offOw;
                List<StandardPropWrite> offStd;
                if (!writeMaterial) {
                    WriteClosedFilePropsBatch(row.Path, effectiveWrites, ow, false, null, out offCustom, out offOw, out offStd);
                    VerifyClosedFilePersisted(row.Path, offCustom, offOw, offStd, false, "");
                    actualMaterial = row.Material ?? "";
                    return "";
                }
                string offlineMat = expectedMat;
                SyncMaterialMirrorWrites(effectiveWrites, offlineMat);
                WriteClosedFilePropsBatch(row.Path, effectiveWrites, ow, true, offlineMat, out offCustom, out offOw, out offStd);
                VerifyClosedFilePersisted(row.Path, offCustom, offOw, offStd, true, offlineMat);
                actualMaterial = offlineMat;
                return "";
            } catch (Exception e) {
                Log.Write("PropCardWrite " + row.Path, e);
                return "写不进去：" + Message(e);
            }
        }

        bool IsPathOpenInDocuments(string path){
            if (app == null || string.IsNullOrEmpty(path)) return false;
            string target = Key(path);
            try {
                var docs = app.Documents;
                for (int i = 1; i <= docs.Count; i++) {
                    object d = docs.Item(i);
                    if (d != null && string.Equals(Key(FullName(d)), target, StringComparison.OrdinalIgnoreCase)) return true;
                }
            } catch { }
            return false;
        }

        sealed class StandardPropWrite {
            public readonly StandardPropSpec Spec;
            public readonly string Value;
            public readonly bool Required;
            public StandardPropWrite(StandardPropSpec spec, string value, bool required){
                Spec = spec;
                Value = value ?? "";
                Required = required;
            }
        }

        static void AddOrReplaceStandardWrite(List<StandardPropWrite> list, StandardPropSpec spec, string value, bool required){
            if (spec == null) return;
            for (int i = 0; i < list.Count; i++) {
                if (string.Equals(list[i].Spec.CanonicalKey, spec.CanonicalKey, StringComparison.OrdinalIgnoreCase)) {
                    if (required || !list[i].Required) {
                        list[i] = new StandardPropWrite(spec, value ?? "", list[i].Required || required);
                    }
                    return;
                }
            }
            list.Add(new StandardPropWrite(spec, value ?? "", required));
        }

        // 将逻辑属性写入表拆分为「Custom 自定义属性」与「标准 OLE 属性（SummaryInformation / DocumentSummaryInformation / ProjectInformation）」：
        //   · 显式写入标准属性（如「作者」「版本号」「类别」）直接写标准属性集（并顺带更新文件里已存在的遗留 Custom 同名键，绝不凭空造新 Custom 键）；
        //   · 显式写入「作者」且文件已有 Custom["设计"] 时自动镜像同步，显式写入「设计」时自动镜像同步 SummaryInformation["作者"]；
        //   · 显式写入「零件名称/零件名」「图号」「项目名称」「版本号1」时尽力同步到对应的标准 OLE 属性（标题 / Document Number / Project Name / Revision）。
        static void BuildWritePlan(
            List<KeyValuePair<string, string>> effectiveWrites,
            HashSet<string> ow,
            IDictionary<string, int> existingCustomKeys,
            out List<KeyValuePair<string, string>> customWrites,
            out HashSet<string> customOw,
            out List<StandardPropWrite> stdWrites){
            customWrites = new List<KeyValuePair<string, string>>();
            customOw = ow == null ? null : new HashSet<string>(ow, StringComparer.OrdinalIgnoreCase);
            stdWrites = new List<StandardPropWrite>();
            if (effectiveWrites == null || effectiveWrites.Count == 0) return;

            var explicitStd = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var customAdded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string explicitAuthorVal = null;
            string explicitDesignVal = null;
            string explicitRevVal = null;
            string explicitVer1Val = null;
            string explicitPartNameVal = null;
            string explicitDnoVal = null;
            string explicitProjNameVal = null;

            for (int i = 0; i < effectiveWrites.Count; i++) {
                var pair = effectiveWrites[i];
                string k = pair.Key ?? "";
                string v = pair.Value ?? "";
                bool allowOverwrite = ow == null || ow.Contains(k);
                var spec = PropCardStandardProps.Find(k);
                if (spec != null) {
                    if (!allowOverwrite) continue;
                    AddOrReplaceStandardWrite(stdWrites, spec, v, true);
                    explicitStd.Add(spec.CanonicalKey);
                    if (string.Equals(spec.CanonicalKey, "作者", StringComparison.Ordinal)) explicitAuthorVal = v;
                    else if (string.Equals(spec.CanonicalKey, "版本号", StringComparison.Ordinal)) explicitRevVal = v;

                    // 若文件此前已被旧版插件写过遗留 Custom 同名键（如 Custom["作者"] / Custom["Author"]），全部同步覆盖防止旧值残留
                    if (existingCustomKeys != null) {
                        var legacyKeys = FindAllExistingKeysForSpec(existingCustomKeys, k, spec);
                        for (int li = 0; li < legacyKeys.Count; li++) {
                            string legacyKey = legacyKeys[li];
                            if (customAdded.Add(legacyKey)) {
                                customWrites.Add(new KeyValuePair<string, string>(legacyKey, v));
                                if (customOw != null) customOw.Add(legacyKey);
                            }
                        }
                    }
                    continue;
                }

                if (customAdded.Add(k)) {
                    customWrites.Add(pair);
                }
                if (!allowOverwrite) continue;
                if (string.Equals(k, "设计", StringComparison.Ordinal)) explicitDesignVal = v;
                else if (string.Equals(k, "版本号1", StringComparison.Ordinal)) explicitVer1Val = v;
                else if (string.Equals(k, "零件名", StringComparison.Ordinal) || string.Equals(k, "零件名称", StringComparison.Ordinal)) {
                    if (explicitPartNameVal == null || string.Equals(k, "零件名", StringComparison.Ordinal)) explicitPartNameVal = v;
                } else if (string.Equals(k, "图号", StringComparison.Ordinal) || string.Equals(k, "零件图号", StringComparison.Ordinal)) {
                    if (explicitDnoVal == null || string.Equals(k, "图号", StringComparison.Ordinal)) explicitDnoVal = v;
                } else if (string.Equals(k, "项目名称", StringComparison.Ordinal)) {
                    explicitProjNameVal = v;
                }
            }

            if (explicitAuthorVal != null && !customAdded.Contains("设计") && existingCustomKeys != null && existingCustomKeys.ContainsKey("设计")) {
                string designKey = FindExistingKey(existingCustomKeys, "设计", "设计");
                if (designKey.Length > 0 && customAdded.Add(designKey)) {
                    customWrites.Add(new KeyValuePair<string, string>(designKey, explicitAuthorVal));
                    if (customOw != null) customOw.Add(designKey);
                }
            }
            if (explicitDesignVal != null && !explicitStd.Contains("作者")) {
                var authorSpec = PropCardStandardProps.Find("作者");
                AddOrReplaceStandardWrite(stdWrites, authorSpec, explicitDesignVal, true);
                if (existingCustomKeys != null) {
                    var legacyKeys = FindAllExistingKeysForSpec(existingCustomKeys, "作者", authorSpec);
                    for (int li = 0; li < legacyKeys.Count; li++) {
                        string legacyKey = legacyKeys[li];
                        if (customAdded.Add(legacyKey)) {
                            customWrites.Add(new KeyValuePair<string, string>(legacyKey, explicitDesignVal));
                            if (customOw != null) customOw.Add(legacyKey);
                        }
                    }
                }
            }
            if (explicitRevVal != null && !customAdded.Contains("版本号1") && existingCustomKeys != null && existingCustomKeys.ContainsKey("版本号1")) {
                string ver1Key = FindExistingKey(existingCustomKeys, "版本号1", "版本号1");
                if (ver1Key.Length > 0 && customAdded.Add(ver1Key)) {
                    customWrites.Add(new KeyValuePair<string, string>(ver1Key, explicitRevVal));
                    if (customOw != null) customOw.Add(ver1Key);
                }
            }
            if (explicitVer1Val != null && !explicitStd.Contains("版本号")) {
                var revSpec = PropCardStandardProps.Find("版本号");
                AddOrReplaceStandardWrite(stdWrites, revSpec, explicitVer1Val, false);
                if (existingCustomKeys != null) {
                    var legacyKeys = FindAllExistingKeysForSpec(existingCustomKeys, "版本号", revSpec);
                    for (int li = 0; li < legacyKeys.Count; li++) {
                        string legacyKey = legacyKeys[li];
                        if (customAdded.Add(legacyKey)) {
                            customWrites.Add(new KeyValuePair<string, string>(legacyKey, explicitVer1Val));
                            if (customOw != null) customOw.Add(legacyKey);
                        }
                    }
                }
            }
            if (explicitPartNameVal != null && !explicitStd.Contains("标题")) {
                AddOrReplaceStandardWrite(stdWrites, PropCardStandardProps.Find("标题"), explicitPartNameVal, false);
            }
            if (explicitDnoVal != null && !explicitStd.Contains("文档号")) {
                AddOrReplaceStandardWrite(stdWrites, PropCardStandardProps.Find("文档号"), explicitDnoVal, false);
            }
            if (explicitProjNameVal != null && !explicitStd.Contains("项目名")) {
                AddOrReplaceStandardWrite(stdWrites, PropCardStandardProps.Find("项目名"), explicitProjNameVal, false);
            }
        }

        static List<string> FindAllExistingKeysForSpec(IDictionary<string, int> existingKeys, string fieldKey, StandardPropSpec spec){
            var matches = new List<string>();
            if (existingKeys == null) return matches;
            foreach (var k in existingKeys.Keys) {
                bool hit = (!string.IsNullOrEmpty(fieldKey) && string.Equals(k, fieldKey, StringComparison.OrdinalIgnoreCase))
                    || (spec != null && string.Equals(k, spec.CanonicalKey, StringComparison.OrdinalIgnoreCase));
                if (!hit && spec != null) {
                    for (int i = 0; i < spec.ComNames.Length; i++) {
                        if (string.Equals(k, spec.ComNames[i], StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                    }
                }
                if (hit) matches.Add(k);
            }
            return matches;
        }

        static string FindExistingKey(IDictionary<string, int> existingKeys, string keyA, string keyB){
            if (existingKeys == null) return "";
            foreach (var k in existingKeys.Keys) {
                if (string.Equals(k, keyA, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(k, keyB, StringComparison.OrdinalIgnoreCase)) {
                    return k;
                }
            }
            return "";
        }

        void ApplyDocPropertyWrites(
            object doc,
            List<KeyValuePair<string, string>> effectiveWrites,
            HashSet<string> ow,
            out List<KeyValuePair<string, string>> customWrites,
            out HashSet<string> customOw,
            out List<StandardPropWrite> stdWrites){
            List<KeyValuePair<string, string>> outCustom = null;
            HashSet<string> outOw = ow;
            List<StandardPropWrite> outStd = null;
            Attempt("写内存文档属性", () => {
                var sets = DocPropertySets(doc);
                var custom = sets.Item("Custom");
                var existingCustom = DocNames(custom);
                BuildWritePlan(effectiveWrites, ow, existingCustom, out outCustom, out outOw, out outStd);
                if (outCustom.Count > 0) {
                    PutDocCore(custom, outCustom, outOw);
                    try { custom.Save(); } catch { }
                }
                if (outStd.Count > 0) {
                    PutDocStandardProps(sets, outStd);
                }
                // 必须显式调用 PropertySets.Save()，将 Custom 与标准 OLE 属性改动一并冲刷进天工文档存储
                sets.Save();
                return true;
            });
            customWrites = outCustom ?? new List<KeyValuePair<string, string>>();
            customOw = outOw;
            stdWrites = outStd ?? new List<StandardPropWrite>();
        }

        static void PutDocStandardProps(F.PropertySets sets, List<StandardPropWrite> stdWrites){
            if (sets == null || stdWrites == null || stdWrites.Count == 0) return;
            var touchedSets = new List<F.Properties>();
            for (int i = 0; i < stdWrites.Count; i++) {
                var w = stdWrites[i];
                var set = FindDocPropertySet(sets, w.Spec.SetName);
                if (set == null) {
                    if (w.Required) throw new InvalidOperationException("找不到标准属性集「" + w.Spec.SetName + "」（字段：" + w.Spec.CanonicalKey + "）");
                    continue;
                }
                int idx = FindDocStandardPropIndex(set, w.Spec);
                if (idx < 1) {
                    if (w.Required) throw new InvalidOperationException("标准属性集「" + w.Spec.SetName + "」中缺少「" + w.Spec.CanonicalKey + "」属性");
                    continue;
                }
                object val = w.Value ?? "";
                try {
                    set.Item(idx).set_Value(ref val);
                    if (!touchedSets.Contains(set)) touchedSets.Add(set);
                } catch (Exception e) {
                    if (w.Required) throw new InvalidOperationException("标准属性「" + w.Spec.CanonicalKey + "」写不进去：" + Message(e));
                }
            }
            for (int i = 0; i < touchedSets.Count; i++) {
                try { touchedSets[i].Save(); } catch { }
            }
        }

        static void PutFileStandardProps(object setsFile, List<StandardPropWrite> stdWrites){
            if (setsFile == null || stdWrites == null || stdWrites.Count == 0) return;
            var touchedSets = new List<object>();
            for (int i = 0; i < stdWrites.Count; i++) {
                var w = stdWrites[i];
                object set = FindFilePropertySet(setsFile, w.Spec.SetName);
                if (set == null) {
                    if (w.Required) throw new InvalidOperationException("找不到标准属性集「" + w.Spec.SetName + "」（字段：" + w.Spec.CanonicalKey + "）");
                    continue;
                }
                int idx = FindFileStandardPropIndex(set, w.Spec);
                if (idx < 0) {
                    if (w.Required) throw new InvalidOperationException("标准属性集「" + w.Spec.SetName + "」中缺少「" + w.Spec.CanonicalKey + "」属性");
                    continue;
                }
                try {
                    object prop = Late.Get(set, "Item", idx);
                    Late.Set(prop, "Value", w.Value ?? "");
                    if (!touchedSets.Contains(set)) touchedSets.Add(set);
                } catch (Exception e) {
                    if (w.Required) throw new InvalidOperationException("标准属性「" + w.Spec.CanonicalKey + "」写不进去：" + Message(e));
                }
            }
            for (int i = 0; i < touchedSets.Count; i++) {
                try { Late.Call(touchedSets[i], "Save"); } catch { }
            }
        }

        void VerifyDocAllWritten(
            object doc,
            List<KeyValuePair<string, string>> customWrites,
            HashSet<string> customOw,
            List<StandardPropWrite> stdWrites){
            if (customWrites != null && customWrites.Count > 0) VerifyDocWritten(doc, customWrites, customOw);
            if (stdWrites != null && stdWrites.Count > 0) VerifyDocStandardWritten(doc, stdWrites);
        }

        void VerifyDocStandardWritten(object doc, List<StandardPropWrite> stdWrites){
            var bad = Attempt("回读核验内存标准属性", () => {
                var errs = new List<string>();
                var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ReadDocStandardProps(doc, current);
                for (int i = 0; i < stdWrites.Count; i++) {
                    var w = stdWrites[i];
                    if (!w.Required) continue;
                    string actual;
                    if (!current.TryGetValue(w.Spec.CanonicalKey, out actual)) {
                        errs.Add(w.Spec.CanonicalKey + "(标准属性缺失)");
                        continue;
                    }
                    string exp = PropCardRow.Clean(w.Value);
                    if (!string.Equals(actual ?? "", exp, StringComparison.Ordinal)) {
                        errs.Add(w.Spec.CanonicalKey + "(实际=" + (actual ?? "") + ", 期望=" + exp + ")");
                    }
                }
                return errs;
            });
            if (bad != null && bad.Count > 0) {
                throw new InvalidOperationException("内存标准属性回读不一致：" + string.Join("；", bad.ToArray()));
            }
        }

        static void VerifyFileStandardWritten(object sets, List<StandardPropWrite> stdWrites){
            if (stdWrites == null || stdWrites.Count == 0) return;
            var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ReadFileStandardProps(sets, current);
            var errs = new List<string>();
            for (int i = 0; i < stdWrites.Count; i++) {
                var w = stdWrites[i];
                if (!w.Required) continue;
                string actual;
                if (!current.TryGetValue(w.Spec.CanonicalKey, out actual)) {
                    errs.Add(w.Spec.CanonicalKey + "(标准属性缺失)");
                    continue;
                }
                string exp = PropCardRow.Clean(w.Value);
                if (!string.Equals(actual ?? "", exp, StringComparison.Ordinal)) {
                    errs.Add(w.Spec.CanonicalKey + "(实际=" + (actual ?? "") + ", 期望=" + exp + ")");
                }
            }
            if (errs.Count > 0) {
                throw new InvalidOperationException("磁盘标准属性回读不一致：" + string.Join("；", errs.ToArray()));
            }
        }

        void MarkPathWritten(string path){
            if (app == null || string.IsNullOrEmpty(path)) return;
            string k = Key(path);
            if (writeSessionDepth > 0) {
                sessionWrittenPaths.Add(k);
            } else {
                RefreshOpenDraftsReferencing(new HashSet<string>(new[] { k }, StringComparer.OrdinalIgnoreCase));
            }
        }

        // 属性写入完成后刷新天工里所有已打开且引用了改动模型的工程图属性文本缓存（标题栏 %{作者|R1} / %{设计/CP|R1} 等立即生效）
        void RefreshOpenDraftsReferencing(HashSet<string> writtenPaths){
            if (app == null || writtenPaths == null || writtenPaths.Count == 0) return;
            try {
                var docs = app.Documents;
                for (int i = 1; i <= docs.Count; i++) {
                    SolidEdgeDraft.DraftDocument dft = null;
                    try { dft = docs.Item(i) as SolidEdgeDraft.DraftDocument; } catch { }
                    if (dft == null) continue;
                    if (!DraftReferencesAnyPath(dft, writtenPaths)) continue;
                    try {
                        Attempt("刷新工程图属性文本缓存", () => { dft.UpdatePropertyTextCacheAndDisplay(); return true; });
                        Idle();
                    } catch {
                        try {
                            Attempt("刷新工程图属性显示", () => { dft.UpdatePropertyTextDisplay(); return true; });
                            Idle();
                        } catch (Exception ex) {
                            Log.Write("PropCardRefreshDraft " + FullName(dft), ex);
                        }
                    }
                }
            } catch (Exception e) {
                Log.Write("PropCardRefreshDrafts", e);
            }
        }

        bool DraftReferencesAnyPath(SolidEdgeDraft.DraftDocument dft, HashSet<string> targetPaths){
            try {
                var links = dft.ModelLinks;
                for (int i = 1; i <= links.Count; i++) {
                    var lk = links.Item(i);
                    string lf = "";
                    try { lf = lk.FileName ?? ""; } catch { }
                    if (lf.Length > 0 && targetPaths.Contains(Key(lf))) return true;
                    A.AssemblyDocument asm = null;
                    try { asm = lk.ModelDocument as A.AssemblyDocument; } catch { }
                    if (asm != null && AssemblyReferencesAnyPath(asm, targetPaths, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0)) {
                        return true;
                    }
                }
            } catch { }
            return false;
        }

        static bool AssemblyReferencesAnyPath(A.AssemblyDocument asm, HashSet<string> targetPaths, HashSet<string> visited, int depth){
            if (asm == null || depth > 6) return false;
            string fn = FullName(asm);
            if (fn.Length > 0 && !visited.Add(Key(fn))) return false;
            try {
                foreach (A.Occurrence o in asm.Occurrences) {
                    string f = "";
                    try { f = o.OccurrenceFileName ?? ""; } catch { }
                    if (f.Length > 0 && targetPaths.Contains(Key(f))) return true;
                    bool sub = false;
                    try { sub = o.Subassembly; } catch { }
                    if (sub && f.Length > 0 && !visited.Contains(Key(f))) {
                        try {
                            var child = o.OccurrenceDocument as A.AssemblyDocument;
                            if (child != null && AssemblyReferencesAnyPath(child, targetPaths, visited, depth + 1)) return true;
                        } catch { }
                    }
                }
            } catch { }
            return false;
        }

        string WriteClosedFileViaTempOpen(
            string path,
            List<KeyValuePair<string, string>> effectiveWrites,
            HashSet<string> ow,
            bool writeMaterial,
            string expectedMat){
            string appliedMat = expectedMat;
            bool wasAlreadyOpen = false;
            List<KeyValuePair<string, string>> customWrites = null;
            HashSet<string> customOw = ow;
            List<StandardPropWrite> stdWrites = null;
            using (BeginWriteSessionForOpenDoc()) {
                sessionNeedsFocusRestore = true;
                EnsureSessionUiSuppressed();
                wasAlreadyOpen = IsPathOpenInDocuments(path);
                object tempDoc = null;
                try {
                    tempDoc = Attempt("临时打开文件写入属性", () => app.Documents.Open(path));
                    Idle();
                    if (tempDoc == null) {
                        throw new InvalidOperationException("天工未能打开文件以写入属性。");
                    }
                    if (SafeBoolProp(tempDoc, "ReadOnly")) {
                        throw new InvalidOperationException("文件以只读方式打开，无法保存属性修改。");
                    }

                    if (writeMaterial) {
                        appliedMat = WriteDocMaterial(tempDoc, expectedMat);
                        SyncMaterialMirrorWrites(effectiveWrites, appliedMat);
                    }
                    if (effectiveWrites != null && effectiveWrites.Count > 0) {
                        ApplyDocPropertyWrites(tempDoc, effectiveWrites, ow, out customWrites, out customOw, out stdWrites);
                    }
                    if (effectiveWrites != null && effectiveWrites.Count > 0) VerifyDocAllWritten(tempDoc, customWrites, customOw, stdWrites);
                    if (writeMaterial) VerifyDocMaterialWritten(tempDoc, appliedMat);

                    Attempt("保存临时打开文档", () => {
                        tempDoc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, tempDoc, null);
                        return true;
                    });
                    Idle();
                    if (SafeBoolProp(tempDoc, "Dirty")) {
                        throw new InvalidOperationException("保存文档后仍显示未保存（Dirty=true），属性修改未落盘。");
                    }

                    if (effectiveWrites != null && effectiveWrites.Count > 0) VerifyDocAllWritten(tempDoc, customWrites, customOw, stdWrites);
                    if (writeMaterial) VerifyDocMaterialWritten(tempDoc, appliedMat);
                } finally {
                    if (tempDoc != null && !wasAlreadyOpen) {
                        try {
                            Attempt("关闭临时打开文档", () => { ((F.SolidEdgeDocument)tempDoc).Close(false); return true; });
                        } catch (Exception exClose) {
                            Log.Write("PropCardCloseTemp " + path, exClose);
                        }
                        Idle();
                    }
                }
            }
            if (!wasAlreadyOpen) {
                TryVerifyClosedFilePersistedIfReadable(path, customWrites, customOw, stdWrites, writeMaterial, appliedMat);
            }
            return appliedMat;
        }

        static void WriteClosedFilePropsBatch(
            string path,
            List<KeyValuePair<string, string>> writes,
            HashSet<string> overwriteKeys,
            bool writeMaterial,
            string materialValue,
            out List<KeyValuePair<string, string>> customWrites,
            out HashSet<string> customOw,
            out List<StandardPropWrite> stdWrites){
            customWrites = new List<KeyValuePair<string, string>>();
            customOw = overwriteKeys;
            stdWrites = new List<StandardPropWrite>();
            object setsFile = null;
            try {
                setsFile = NewFileProperties();
                Late.Call(setsFile, "Open", path, false);
                if (writeMaterial) {
                    WriteClosedFileMaterialOnSets(setsFile, materialValue);
                }
                if (writes != null && writes.Count > 0) {
                    object customFile = Late.Get(setsFile, "Item", "Custom");
                    var existingCustom = FileNames(customFile);
                    BuildWritePlan(writes, overwriteKeys, existingCustom, out customWrites, out customOw, out stdWrites);
                    if (customWrites.Count > 0) {
                        PutFile(customFile, customWrites, customOw);
                        VerifyFileWritten(customFile, customWrites, customOw);
                        try { Late.Call(customFile, "Save"); } catch { }
                    }
                    if (stdWrites.Count > 0) {
                        PutFileStandardProps(setsFile, stdWrites);
                        VerifyFileStandardWritten(setsFile, stdWrites);
                    }
                }
                Late.Call(setsFile, "Save");
            } finally {
                Close(setsFile);
            }
        }

        static bool SyncMaterialMirrorWrites(List<KeyValuePair<string, string>> writes, string appliedMat){
            bool changed = false;
            if (writes == null || writes.Count == 0) return false;
            string cleanVal = appliedMat ?? "";
            for (int i = 0; i < writes.Count; i++) {
                string k = writes[i].Key;
                if (IsCustomMaterialKey(k) && !string.Equals(writes[i].Value ?? "", cleanVal, StringComparison.Ordinal)) {
                    writes[i] = new KeyValuePair<string, string>(k, cleanVal);
                    changed = true;
                }
            }
            return changed;
        }

        string WriteDocMaterial(object doc, string expectedMat){
            bool hasMmSlotBefore;
            DocMechanicalMaterial(doc, out hasMmSlotBefore);
            if (hasMmSlotBefore && expectedMat.Length > 0 && app != null) {
                string libName, exactMatName;
                if (TryResolveLibraryMaterial(expectedMat, out libName, out exactMatName)) {
                    try {
                        var mt = Attempt("获取天工材料表", () => (F.MatTable)app.GetMaterialTable());
                        if (mt != null) {
                            Attempt("套用内存文档材料库材质", () => {
                                mt.ApplyMaterialToDoc(doc, exactMatName, libName);
                                return true;
                            });
                            bool hasMmProp;
                            string back = DocMechanicalMaterial(doc, out hasMmProp);
                            string cleanExact = PropCardRow.Clean(exactMatName);
                            if (hasMmProp && cleanExact.Length > 0 && string.Equals(back, cleanExact, StringComparison.Ordinal)) {
                                return back;
                            }
                        }
                    } catch (Exception ex) {
                        Log.Write("PropCardApplyMatDoc", ex);
                    }
                }
            }

            // 材料库无同名条目、清空材料、或套用材料库失败时，直接写入 MechanicalModeling（缺失材料槽位时退回同步全部已有 Custom「材料」/「Material」键或新建「材料」）
            Attempt("写内存文档材料属性", () => {
                var sets = DocPropertySets(doc);
                F.Properties mm = FindDocPropertySet(sets, "MechanicalModeling");
                if (mm != null) {
                    int idx = FindDocMaterialPropIndex(doc, mm);
                    if (idx >= 1) {
                        object val = expectedMat ?? "";
                        mm.Item(idx).set_Value(ref val);
                        try { mm.Save(); } catch { }
                        sets.Save();
                        return true;
                    }
                }
                var custom = sets.Item("Custom");
                var fallbackWrites = BuildFallbackCustomMaterialWrites(DocNames(custom).Keys, expectedMat ?? "");
                var owMat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < fallbackWrites.Count; i++) owMat.Add(fallbackWrites[i].Key);
                PutDocCore(custom, fallbackWrites, owMat);
                try { custom.Save(); } catch { }
                sets.Save();
                return true;
            });
            return expectedMat ?? "";
        }

        static List<KeyValuePair<string, string>> BuildFallbackCustomMaterialWrites(IEnumerable<string> existingCustomKeys, string value){
            var list = new List<KeyValuePair<string, string>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingCustomKeys != null) {
                foreach (string k in existingCustomKeys) {
                    if (IsCustomMaterialKey(k) && seen.Add(k)) {
                        list.Add(new KeyValuePair<string, string>(k, value ?? ""));
                    }
                }
            }
            if (list.Count == 0) {
                list.Add(new KeyValuePair<string, string>("材料", value ?? ""));
            }
            return list;
        }

        void VerifyDocMaterialWritten(object doc, string expectedMat){
            string cleanExpected = PropCardRow.Clean(expectedMat);
            string err = Attempt("回读核验内存文档材料", () => {
                bool hasMmProp;
                string mmMat = DocMechanicalMaterial(doc, out hasMmProp);
                if (hasMmProp) {
                    if (!string.Equals(mmMat ?? "", cleanExpected, StringComparison.Ordinal)) {
                        return "材料(实际=" + (mmMat ?? "") + ", 期望=" + cleanExpected + ")";
                    }
                    if (app != null) {
                        try {
                            var mt = (F.MatTable)app.GetMaterialTable();
                            if (mt != null) {
                                string cur = "";
                                mt.GetCurrentMaterialName(doc, out cur);
                                cur = PropCardRow.Clean(cur);
                                if (!string.Equals(cur, cleanExpected, StringComparison.Ordinal)) {
                                    return "材料表(实际=" + cur + ", 期望=" + cleanExpected + ")";
                                }
                            }
                        } catch { }
                    }
                    return "";
                }
                var custom = DocCustom(doc);
                var at = DocNames(custom);
                int matchedKeys = 0;
                foreach (var kv in at) {
                    if (!IsCustomMaterialKey(kv.Key)) continue;
                    matchedKeys++;
                    string val = PropCardRow.Clean(Convert.ToString(custom.Item(kv.Value).get_Value()));
                    if (!string.Equals(val, cleanExpected, StringComparison.Ordinal)) {
                        return kv.Key + "(实际=" + val + ", 期望=" + cleanExpected + ")";
                    }
                }
                if (matchedKeys == 0) return "材料(缺失, 期望=" + cleanExpected + ")";
                return "";
            });
            if (!string.IsNullOrEmpty(err)) {
                throw new InvalidOperationException("内存材料回读不一致：" + err);
            }
        }

        static object FindFilePropertySet(object sets, string setName){
            int count = Convert.ToInt32(Late.Get(sets, "Count"));
            for (int i = 0; i < count; i++) {
                try {
                    object set = Late.Get(sets, "Item", i);
                    string name = Convert.ToString(Late.Get(set, "Name"));
                    if (string.Equals(name, setName, StringComparison.OrdinalIgnoreCase)) return set;
                } catch { }
            }
            return null;
        }

        static int FindFileMaterialPropIndex(object mm){
            int count = Convert.ToInt32(Late.Get(mm, "Count"));
            for (int i = 0; i < count; i++) {
                try {
                    string name = Convert.ToString(Late.Get(Late.Get(mm, "Item", i), "Name"));
                    if (string.Equals(name, "Material", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "材料", StringComparison.Ordinal)) {
                        return i;
                    }
                } catch { }
            }
            return -1;
        }

        static string ReadFileMaterialFromSets(object sets, out bool hasMechanicalMaterialProp){
            hasMechanicalMaterialProp = false;
            object mm = FindFilePropertySet(sets, "MechanicalModeling");
            if (mm != null) {
                int idx = FindFileMaterialPropIndex(mm);
                if (idx >= 0) {
                    hasMechanicalMaterialProp = true;
                    try { return PropCardRow.Clean(Convert.ToString(Late.Get(Late.Get(mm, "Item", idx), "Value"))); } catch { }
                }
            }
            return "";
        }

        static void WriteClosedFileMaterialOnSets(object setsFile, string expectedMat){
            object mm = FindFilePropertySet(setsFile, "MechanicalModeling");
            if (mm != null) {
                int idx = FindFileMaterialPropIndex(mm);
                if (idx >= 0) {
                    object prop = Late.Get(mm, "Item", idx);
                    Late.Set(prop, "Value", expectedMat ?? "");
                    try { Late.Call(mm, "Save"); } catch { }
                    return;
                }
            }
            // 无 MechanicalModeling 材料槽位的旧模板（如 GB 公制装配.asm）退回同步全部已有 Custom「材料」/「Material」键或新建「材料」
            object customFile = Late.Get(setsFile, "Item", "Custom");
            var fallbackWrites = BuildFallbackCustomMaterialWrites(FileNames(customFile).Keys, expectedMat ?? "");
            var owMat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < fallbackWrites.Count; i++) owMat.Add(fallbackWrites[i].Key);
            PutFile(customFile, fallbackWrites, owMat);
            try { Late.Call(customFile, "Save"); } catch { }
        }

        static void TryVerifyClosedFilePersistedIfReadable(
            string path,
            List<KeyValuePair<string, string>> writes,
            HashSet<string> overwriteKeys,
            List<StandardPropWrite> stdWrites,
            bool writeMaterial,
            string expectedMat){
            object sets = null;
            try {
                sets = NewFileProperties();
                try {
                    Late.Call(sets, "Open", path, true);
                } catch {
                    // 外部进程遇 DLP 透明加密文件无法经 FileProperties 打开时跳过 OLE 回读核验（已通过天工进程内 Save + !Dirty + 保存后回读核验）
                    return;
                }
                VerifyClosedFileSets(sets, writes, overwriteKeys, stdWrites, writeMaterial, expectedMat);
            } finally {
                Close(sets);
            }
        }

        static void VerifyClosedFilePersisted(
            string path,
            List<KeyValuePair<string, string>> writes,
            HashSet<string> overwriteKeys,
            List<StandardPropWrite> stdWrites,
            bool writeMaterial,
            string expectedMat){
            object sets = null;
            try {
                sets = NewFileProperties();
                Late.Call(sets, "Open", path, true);
                VerifyClosedFileSets(sets, writes, overwriteKeys, stdWrites, writeMaterial, expectedMat);
            } finally {
                Close(sets);
            }
        }

        static void VerifyClosedFileSets(
            object sets,
            List<KeyValuePair<string, string>> writes,
            HashSet<string> overwriteKeys,
            List<StandardPropWrite> stdWrites,
            bool writeMaterial,
            string expectedMat){
            if (writes != null && writes.Count > 0) {
                object custom = Late.Get(sets, "Item", "Custom");
                VerifyFileWritten(custom, writes, overwriteKeys);
            }
            if (stdWrites != null && stdWrites.Count > 0) {
                VerifyFileStandardWritten(sets, stdWrites);
            }
            if (writeMaterial) {
                string cleanExp = PropCardRow.Clean(expectedMat);
                bool hasMmProp;
                string actual = ReadFileMaterialFromSets(sets, out hasMmProp);
                if (hasMmProp) {
                    if (!string.Equals(actual ?? "", cleanExp, StringComparison.Ordinal)) {
                        throw new InvalidOperationException("磁盘材料存盘后回读不一致：材料(实际=" + (actual ?? "") + ", 期望=" + cleanExp + ")");
                    }
                } else {
                    object custom = FindFilePropertySet(sets, "Custom");
                    if (custom == null) {
                        throw new InvalidOperationException("磁盘材料存盘后回读不一致：缺少 Custom 属性集(期望=" + cleanExp + ")");
                    }
                    var at = FileNames(custom);
                    int matchedKeys = 0;
                    foreach (var kv in at) {
                        if (!IsCustomMaterialKey(kv.Key)) continue;
                        matchedKeys++;
                        string val = PropCardRow.Clean(Convert.ToString(Late.Get(Late.Get(custom, "Item", kv.Value), "Value")));
                        if (!string.Equals(val, cleanExp, StringComparison.Ordinal)) {
                            throw new InvalidOperationException("磁盘材料存盘后回读不一致：" + kv.Key + "(实际=" + val + ", 期望=" + cleanExp + ")");
                        }
                    }
                    if (matchedKeys == 0) {
                        throw new InvalidOperationException("磁盘材料存盘后回读不一致：材料(缺失, 期望=" + cleanExp + ")");
                    }
                }
            }
        }

        static HashSet<string> NormalizeOverwriteSet(ICollection<string> overwriteKeys){
            if (overwriteKeys == null) return null;
            var hs = overwriteKeys as HashSet<string>;
            if (hs != null && hs.Comparer == StringComparer.OrdinalIgnoreCase) return hs;
            return new HashSet<string>(overwriteKeys, StringComparer.OrdinalIgnoreCase);
        }

        // 已有的属性按下标改值，没有的才 Add（不靠"取一下看报不报错"）
        // overwriteKeys：允许覆盖已有值的键（用户编辑 / 同步别名 / 同步默认值）；其余的是「补齐」补的空值 —— 文件里其实已经有这个属性时绝不覆盖
        static void PutFile(object custom, List<KeyValuePair<string, string>> writes, HashSet<string> overwriteKeys){
            var at = FileNames(custom);
            foreach (var pair in writes) {
                int index;
                if (!at.TryGetValue(pair.Key, out index)) {
                    Late.Call(custom, "Add", pair.Key, pair.Value);
                    at = FileNames(custom);
                    continue;
                }
                if (overwriteKeys != null && !overwriteKeys.Contains(pair.Key)) continue;
                bool written = false;
                try {
                    object prop = Late.Get(custom, "Item", index);
                    Late.Set(prop, "Value", pair.Value);
                    string back = Convert.ToString(Late.Get(prop, "Value")) ?? "";
                    written = string.Equals(back, pair.Value ?? "", StringComparison.Ordinal);
                } catch {
                    written = false;
                }
                if (!written) {
                    // 原属性为数值/日期/空类型导致 Value 赋值失败或未生效时，删旧重建为文本属性
                    try {
                        Late.Call(Late.Get(custom, "Item", index), "Delete");
                        Late.Call(custom, "Add", pair.Key, pair.Value);
                        at = FileNames(custom);
                    } catch (Exception e) {
                        throw new InvalidOperationException("「" + pair.Key + "」写不进去（原来不是文字属性？）：" + Message(e));
                    }
                }
            }
        }

        static void VerifyFileWritten(object custom, List<KeyValuePair<string, string>> writes, HashSet<string> overwriteKeys){
            var bad = new List<string>();
            var at = FileNames(custom);
            foreach (var pair in writes) {
                if (overwriteKeys != null && !overwriteKeys.Contains(pair.Key)) continue;
                int idx;
                if (!at.TryGetValue(pair.Key, out idx)) { bad.Add(pair.Key + "(缺失)"); continue; }
                string actual = "";
                try { actual = Convert.ToString(Late.Get(Late.Get(custom, "Item", idx), "Value")) ?? ""; } catch { }
                if (!string.Equals(actual, pair.Value ?? "", StringComparison.Ordinal)) {
                    bad.Add(pair.Key + "(实际=" + actual + ", 期望=" + (pair.Value ?? "") + ")");
                }
            }
            if (bad.Count > 0) {
                throw new InvalidOperationException("磁盘属性回读不一致：" + string.Join("；", bad.ToArray()));
            }
        }

        internal static void PutDoc(F.Properties custom, List<KeyValuePair<string, string>> writes, IDictionary<string, string> edited){
            var ow = edited != null ? new HashSet<string>(edited.Keys, StringComparer.OrdinalIgnoreCase) : null;
            PutDocCore(custom, writes, ow);
        }

        static void PutDocCore(F.Properties custom, List<KeyValuePair<string, string>> writes, HashSet<string> overwriteKeys){
            var at = DocNames(custom);
            foreach (var pair in writes) {
                int index;
                if (!at.TryGetValue(pair.Key, out index)) {
                    custom.Add(pair.Key, pair.Value);
                    at = DocNames(custom);
                    continue;
                }
                if (overwriteKeys != null && !overwriteKeys.Contains(pair.Key)) continue;
                object value = pair.Value;
                bool written = false;
                try {
                    var prop = custom.Item(index);
                    prop.set_Value(ref value);
                    string back = Convert.ToString(prop.get_Value()) ?? "";
                    written = string.Equals(back, pair.Value ?? "", StringComparison.Ordinal);
                } catch {
                    written = false;
                }
                if (!written) {
                    // 原属性为数值/日期/空类型导致 set_Value 失败或未生效时，删旧重建为文本属性
                    try {
                        custom.Item(index).Delete();
                        custom.Add(pair.Key, pair.Value);
                        at = DocNames(custom);
                    } catch (Exception e) {
                        throw new InvalidOperationException("「" + pair.Key + "」写不进去（原来不是文字属性？）：" + Message(e));
                    }
                }
            }
        }

        void VerifyDocWritten(object doc, List<KeyValuePair<string, string>> writes, HashSet<string> overwriteKeys){
            var missingOrDiff = Attempt("回读核验内存文档属性", () => {
                var bad = new List<string>();
                var custom = DocCustom(doc);
                var at = DocNames(custom);
                foreach (var pair in writes) {
                    if (overwriteKeys != null && !overwriteKeys.Contains(pair.Key)) continue;
                    int idx;
                    if (!at.TryGetValue(pair.Key, out idx)) { bad.Add(pair.Key + "(缺失)"); continue; }
                    string actual = "";
                    try { actual = Convert.ToString(custom.Item(idx).get_Value()) ?? ""; } catch { }
                    if (!string.Equals(actual, pair.Value ?? "", StringComparison.Ordinal)) {
                        bad.Add(pair.Key + "(实际=" + actual + ", 期望=" + (pair.Value ?? "") + ")");
                    }
                }
                return bad;
            });
            if (missingOrDiff != null && missingOrDiff.Count > 0) {
                throw new InvalidOperationException("内存属性回读不一致：" + string.Join("；", missingOrDiff.ToArray()));
            }
        }

        internal static bool IsAutoSavableOpenPart(object doc){
            return IsAutoSavableOpenDoc(doc);
        }

        internal static bool IsAutoSavableOpenDoc(object doc){
            if (doc == null) return false;
            if (doc is P.PartDocument || doc is P.SheetMetalDocument || doc is A.AssemblyDocument) return true;
            try {
                object dt = doc.GetType().InvokeMember("Type", BindingFlags.GetProperty, null, doc, null);
                if (dt != null) {
                    int iv = Convert.ToInt32(dt);
                    if (iv == (int)F.DocumentTypeConstants.igPartDocument
                        || iv == (int)F.DocumentTypeConstants.igSheetMetalDocument
                        || iv == (int)F.DocumentTypeConstants.igAssemblyDocument)
                        return true;
                }
            } catch { }
            return false;
        }

        static bool SafeBoolProp(object doc, string name){
            if (doc == null) return false;
            try {
                object v = doc.GetType().InvokeMember(name, BindingFlags.GetProperty, null, doc, null);
                return v != null && Convert.ToBoolean(v);
            } catch { return false; }
        }

        bool TryAutoSaveOpenDoc(object doc, string path, bool isDirectTopDoc){
            if (!IsAutoSavableOpenDoc(doc)) return false;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try {
                if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) return false;
            } catch { return false; }
            if (SafeBoolProp(doc, "InPlaceActivated")) return false;
            // 天工对装配体下挂的 OccurrenceDocument / 工程图引用的 ModelDocument 默认返回 COM ReadOnly=true（即使磁盘文件可写），
            // 仅对用户显式只读打开的顶层文档尊重 COM ReadOnly。
            if (isDirectTopDoc && SafeBoolProp(doc, "ReadOnly")) return false;

            if (TrySaveDocOnce(doc, path, "保存已打开文档")) return true;

            // 天工 2025 实测：对装配子件（OccurrenceDocument）或工程图引用模型调用 MatTable.ApplyMaterialToDoc 后，
            // 文档仍保持 COM ReadOnly=true，直接调 doc.Save() 会抛 E_FAIL（.par）/ E_POINTER（.psm）。
            // 静默经 app.Documents.Open(path) 将同一内存实例提权为可写（ReadOnly=false）→ Save() → Close(false) 仅关掉临时视图，
            // 既能真正落盘并保持 %TSD-Header-###% 加密头，又不关闭外层装配/工程图，会话结束时自动恢复原活动文档焦点。
            if (!isDirectTopDoc && app != null) {
                return TryPromoteAndSaveLoadedDoc(path);
            }
            return false;
        }

        bool TrySaveDocOnce(object doc, string path, string label){
            EnsureSessionAlertsSuppressed();
            try {
                Attempt(label, () => {
                    doc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, doc, null);
                    return true;
                });
                Idle();
                bool stillDirty = SafeBoolProp(doc, "Dirty");
                if (stillDirty) Log.Write("PropCardAutoSaveDirty " + path, "Save() 后文档仍为 Dirty=true");
                return !stillDirty;
            } catch (Exception e) {
                Log.Write("PropCardAutoSave " + path, e);
                return false;
            }
        }

        bool TryPromoteAndSaveLoadedDoc(string path){
            if (app == null || string.IsNullOrEmpty(path)) return false;
            bool wasAlreadyDirect = IsPathOpenInDocuments(path);
            EnsureSessionUiSuppressed();
            sessionNeedsFocusRestore = true;
            object promoted = null;
            try {
                promoted = Attempt("提权打开装配子件以保存材料", () => app.Documents.Open(path));
                Idle();
                if (promoted == null) return false;
                if (SafeBoolProp(promoted, "ReadOnly")) {
                    Log.Write("PropCardPromoteReadOnly " + path, "提权打开后仍为 ReadOnly=true");
                    return false;
                }
                Attempt("保存提权后的装配子件", () => {
                    promoted.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, promoted, null);
                    return true;
                });
                Idle();
                bool stillDirty = SafeBoolProp(promoted, "Dirty");
                if (stillDirty) Log.Write("PropCardPromoteDirty " + path, "提权 Save() 后仍为 Dirty=true");
                return !stillDirty;
            } catch (Exception e) {
                Log.Write("PropCardPromoteSave " + path, e);
                return false;
            } finally {
                if (promoted != null && !wasAlreadyDirect) {
                    try {
                        Attempt("关闭提权临时视图", () => { ((F.SolidEdgeDocument)promoted).Close(false); return true; });
                    } catch (Exception exClose) {
                        Log.Write("PropCardPromoteClose " + path, exClose);
                    }
                    Idle();
                }
            }
        }

        // 后期绑定的异常包在 TargetInvocationException 里，取里面那层的话
        static string Message(Exception e){ return (e is TargetInvocationException && e.InnerException != null ? e.InnerException : e).Message; }

        // ---------- 已打开的文档 ----------

        // 文档的属性集合按接口类型取：从 Documents.Item / OccurrenceDocument 拿到的是裸 IDispatch
        internal static F.PropertySets DocPropertySets(object doc){
            return (F.PropertySets)doc.GetType().InvokeMember("Properties", BindingFlags.GetProperty, null, doc, null);
        }
        internal static F.Properties DocCustom(object doc){
            return DocPropertySets(doc).Item("Custom");
        }

        static F.Properties FindDocPropertySet(F.PropertySets sets, string setName){
            if (sets == null) return null;
            for (int s = 1; s <= sets.Count; s++) {
                try {
                    var set = sets.Item(s);
                    if (string.Equals(set.Name, setName, StringComparison.OrdinalIgnoreCase)) return set;
                } catch { }
            }
            return null;
        }

        static int FindDocMaterialPropIndex(object doc, F.Properties mm){
            if (mm == null) return -1;
            for (int j = 1; j <= mm.Count; j++) {
                try {
                    var p = mm.Item(j);
                    if (string.Equals(p.Name, "Material", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(p.Name, "材料", StringComparison.Ordinal)) {
                        return j;
                    }
                } catch { }
            }
            // 天工实测：已打开的 .asm 执行 ApplyMaterialToDoc 后，MechanicalModeling[1].Name 在内存中会变为空串，槽位仍对应材料
            if (doc is A.AssemblyDocument && mm.Count >= 1) {
                try {
                    if (string.IsNullOrEmpty(mm.Item(1).Name)) return 1;
                } catch { }
            }
            return -1;
        }

        string DocMechanicalMaterial(object doc, out bool hasMechanicalMaterialProp){
            hasMechanicalMaterialProp = false;
            try {
                var sets = DocPropertySets(doc);
                var mm = FindDocPropertySet(sets, "MechanicalModeling");
                if (mm != null) {
                    int idx = FindDocMaterialPropIndex(doc, mm);
                    if (idx >= 1) {
                        hasMechanicalMaterialProp = true;
                        string v = PropCardRow.Clean(Convert.ToString(mm.Item(idx).get_Value()));
                        if (v.Length > 0) return v;
                    }
                }
            } catch { }
            return "";
        }

        // 从内存文档安全读取材料（1-based 枚举，避免按名取不存在属性导致原生异常）
        string DocMaterial(object doc, out bool hasMechanicalMaterialProp){
            string v = DocMechanicalMaterial(doc, out hasMechanicalMaterialProp);
            if (v.Length > 0) return v;
            if (app != null && doc != null) {
                try {
                    var mt = (F.MatTable)app.GetMaterialTable();
                    if (mt != null) {
                        string cur = "";
                        mt.GetCurrentMaterialName(doc, out cur);
                        cur = PropCardRow.Clean(cur);
                        if (cur.Length > 0) {
                            hasMechanicalMaterialProp = true;
                            return cur;
                        }
                    }
                } catch { }
            }
            return "";
        }

        void EnsureOpenedIndex(){
            if (opened != null) return;
            opened = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            directOpenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (app == null) return;
            try {
                Attempt("枚举已打开文档", () => {
                    var docs = app.Documents;
                    for (int i = 1; i <= docs.Count; i++) {
                        object d = docs.Item(i);
                        string fn = FullName(d);
                        Remember(fn, d);
                        if (!string.IsNullOrEmpty(fn)) directOpenPaths.Add(Key(fn));
                        var dft = d as SolidEdgeDraft.DraftDocument;
                        if (dft != null) RememberDraftLinks(dft);
                    }
                    return true;
                });
            } catch (Exception e) { Log.Write("PropCardDocs", e); }
            if (root is SolidEdgeDraft.DraftDocument) RememberDraftLinks((SolidEdgeDraft.DraftDocument)root);
        }

        void RememberDraftLinks(SolidEdgeDraft.DraftDocument dft){
            try {
                var links = dft.ModelLinks;
                for (int i = 1; i <= links.Count; i++) {
                    var link = links.Item(i);
                    try { Remember(link.FileName, link.ModelDocument); } catch (Exception e) { Log.Write("PropCardModelLink", e); }
                }
            } catch (Exception e) { Log.Write("PropCardModelLinks", e); }
        }

        void EnsureOpenAsmOccurrences(){
            if (openAsmOccurrences != null) return;
            openAsmOccurrences = new Dictionary<string, A.Occurrence>(StringComparer.OrdinalIgnoreCase);
            EnsureOpenedIndex();
            var seenAsms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in opened) {
                var asm = kv.Value as A.AssemblyDocument;
                if (asm != null && seenAsms.Add(kv.Key)) WalkOpenOccurrences(asm, openAsmOccurrences, seenAsms);
            }
        }

        void WalkOpenOccurrences(A.AssemblyDocument asm, Dictionary<string, A.Occurrence> target, HashSet<string> seenAsms){
            try {
                foreach (A.Occurrence o in asm.Occurrences) {
                    string file = null;
                    try { file = o.OccurrenceFileName; } catch { }
                    if (string.IsNullOrEmpty(file)) continue;
                    string k = Key(file);
                    if (!target.ContainsKey(k)) target[k] = o;
                    bool sub = false;
                    try { sub = o.Subassembly; } catch { }
                    if (sub && seenAsms.Add(k)) {
                        try {
                            var oc = o;
                            var child = Attempt("读打开装配的子装配", () => oc.OccurrenceDocument) as A.AssemblyDocument;
                            if (child != null) WalkOpenOccurrences(child, target, seenAsms);
                        } catch { }
                    }
                }
            } catch { }
        }

        object FindDirectOpenedDocument(string path){
            if (app == null) return null;
            EnsureOpenedIndex();
            object hit;
            if (opened.TryGetValue(Key(path), out hit) && IsDocAlive(hit)) return hit;
            return null;
        }

        static bool IsDocAlive(object doc){
            if (doc == null) return false;
            try { return Convert.ToString(doc.GetType().InvokeMember("FullName", BindingFlags.GetProperty, null, doc, null)).Length > 0; }
            catch { return false; }
        }

        internal object FindLoadedDocument(string path){ return LoadedDocument(path); }

        // 文件在不在 CAD 内存里：打开着的文档、打开着的工程图引用的模型、当前装配及所有已打开装配里引用它的实例
        // （加密文件在内存里时属性组件写不进去，只能写内存里那份 —— 工程图引用的零件就是这样，0.8.0 现场）
        object LoadedDocument(string path){
            bool ignored;
            return LoadedDocument(path, out ignored);
        }

        object LoadedDocument(string path, out bool isDirectTopDoc){
            isDirectTopDoc = false;
            if (app == null) return null;
            string k = Key(path);
            EnsureOpenedIndex();
            object hit;
            if (opened.TryGetValue(k, out hit) && IsDocAlive(hit)) {
                isDirectTopDoc = directOpenPaths != null && directOpenPaths.Contains(k);
                return hit;
            }
            A.Occurrence o;
            if (occurrences.TryGetValue(k, out o)) {
                try { var oc = o; object d = Attempt("取当前装配实例文档", () => oc.OccurrenceDocument); if (d != null) return d; } catch { }
            }
            // 「扫描文件夹 / 添加文件」或用户另行打开了别的装配时，也检查全部已打开装配里的实例，防止误写磁盘触发天工冲突弹窗
            EnsureOpenAsmOccurrences();
            if (openAsmOccurrences.TryGetValue(k, out o)) {
                try { var oc = o; object d = Attempt("取已打开装配实例文档", () => oc.OccurrenceDocument); if (d != null) return d; } catch { }
            }
            return null;
        }

        T Attempt<T>(string what, Func<T> action){
            for (int i = 0; ; i++) {
                try { return action(); }
                catch (Exception e) {
                    var ce = e as COMException ?? (e.InnerException as COMException);
                    if (ce == null) throw;
                    int hr = ce.ErrorCode;
                    bool retryable = hr == unchecked((int)0x80010001) || hr == unchecked((int)0x8001010A) || hr == unchecked((int)0x80010100);
                    if (!retryable || i >= 8) throw;
                    try { if (app != null) app.DoIdle(); } catch { }
                    System.Threading.Thread.Sleep(200);
                }
            }
        }

        void Remember(string file, object doc){ if (!string.IsNullOrEmpty(file) && doc != null && !opened.ContainsKey(Key(file))) opened[Key(file)] = doc; }

        static string Key(string path){ try { return Path.GetFullPath(path); } catch { return path ?? ""; } }

        // ---------- 属性组件 ----------

        static object NewFileProperties(){
            var type = Type.GetTypeFromProgID("SolidEdge.FileProperties");
            if (type == null) throw new InvalidOperationException("找不到天工属性组件 SolidEdge.FileProperties。");
            return Activator.CreateInstance(type);
        }

        // 及时关掉并释放：不释放的话文件句柄留在 CAD 进程里，后面保存这个文件会报占用
        static void Close(object sets){
            if (sets == null) return;
            try { Late.Call(sets, "Close"); } catch { }
            try { Marshal.FinalReleaseComObject(sets); } catch { }
        }

        // 按名字后期绑定（IDispatch 每次现查成员编号，不像 dynamic 那样按接口类型缓存，见文件头）
        static class Late {
            const BindingFlags Read = BindingFlags.InvokeMethod | BindingFlags.GetProperty;
            public static object Get(object o, string name, params object[] args){ return o.GetType().InvokeMember(name, Read, null, o, args); }
            public static void Call(object o, string name, params object[] args){ o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args); }
            public static void Set(object o, string name, object value){ o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { value }); }
        }
    }
}
