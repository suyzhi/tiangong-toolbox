using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace TianGongCadSuite {
    public enum LineupEmbedMode {
        AppendToSheet = 0,
        UpdateLastBatch = 1
    }

    public sealed class LineupEmbedRequest {
        public string WorkbookPath = "";
        public LineupProject Project;
        public List<int> PageIndices = new List<int>();
        public LineupEmbedMode Mode = LineupEmbedMode.AppendToSheet;
        public LineupEmbedBatch PreviousBatch;
        public string CadAssetsDir = "";
        public bool SkipExistingNumbersInTarget = true;
    }

    public sealed class LineupEmbedResult {
        public string WorkbookPath = "";
        public string BackupPath = "";
        public string SheetName = "";
        public string EngineName = "";
        public bool WasAlreadyOpen;
        public bool SavedToDisk;
        public bool ReplacedBlankTemplate;
        public int PagesEmbedded;
        public int PagesSkippedAllExisting;
        public int CalloutsWritten;
        public int ArrowsWritten;
        public int SkippedExistingNumbersCount;
        public List<string> SkippedExistingNumbersSample = new List<string>();
        public LineupEmbedBatch Batch;
    }

    public sealed class LineupRollbackResult {
        public string WorkbookPath = "";
        public string SheetName = "";
        public string EngineName = "";
        public bool WasAlreadyOpen;
        public bool SavedToDisk;
        public int DeletedShapes;
        public int DeletedRows;
    }

    // 通过本机官方 Excel / WPS COM Automation 接口，将 CAD 位置图（LineUP第三版_CAD）直接嵌入既有/透明加密 Lineup 工作簿：
    //   · 仅操作「LineUP第三版_CAD」页签，原表 BOM / 配置表 / 更新日志 / 工序流程 / 气路图 / 签字页 / .xlsm 宏 / %TSD 加密全部原封不动；
    //   · 若原表正在 WPS / Excel 中打开：直接实时追加到打开窗口（不强行保存），配合批次标记支持插件侧一键精确撤回；
    //   · 若原表未打开：先通过 SaveCopyAs 自动保留同扩展名加密备份（.bak.xlsx/.bak.xlsm），再写入保存并安全释放后台进程；
    //   · 自动识别原表真实 BOM 页签名与列号，写入严格对齐公司模板的 ='BOM'!A行号 + VLOOKUP 公式，并自动静默剔除原表旧图已标编号。
    internal static class LineupExcelComWriter {
        const int MaxBomRows = 5000;
        const int MaxBomCols = 30;
        const int ComWriteTimeoutMs = 45000;
        const int RpcECallRejected = unchecked((int)0x80010001);
        const int RpcEServerCallRetryLater = unchecked((int)0x8001010A);
        const int MsoAutomationSecurityForceDisable = 3;

        // Excel / WPS COM 颜色常量（严格采用 OLE BGR 字节序：R + G*256 + B*65536）
        const int ColorBlack = 0x000000;
        const int ColorWhite = 0xFFFFFF;
        const int ColorYellow = 0x00FFFF;     // #FFFF00
        const int ColorRed = 0x0000FF;        // #FF0000
        const int ColorWarnFill = 0xCCF2FF;   // #FFF2CC

        // Excel / WPS COM 枚举常量
        const int XlCenter = -4108;
        const int XlLeft = -4131;
        const int XlRight = -4152;
        const int XlEdgeLeft = 7;
        const int XlEdgeTop = 8;
        const int XlEdgeBottom = 9;
        const int XlEdgeRight = 10;
        const int XlInsideVertical = 11;
        const int XlInsideHorizontal = 12;
        const int XlContinuous = 1;
        const int XlLineStyleNone = -4142;
        const int XlThin = 2;
        const int XlMedium = -4138;
        const int MsoConnectorStraight = 1;
        const int MsoArrowheadNone = 1;
        const int MsoArrowheadTriangle = 2;
        const int MsoArrowheadWidthMedium = 2;
        const int MsoArrowheadLengthMedium = 2;
        const int XlMoveAndSize = 1;
        const int XlMove = 2;

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);
        [DllImport("ole32.dll")]
        static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable prot);
        [DllImport("ole32.dll")]
        static extern int CreateBindCtx(int reserved, out IBindCtx ppbc);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetLongPathName(string lpszShortPath, System.Text.StringBuilder lpszLongPath, uint cchBuffer);

        static string NormalizeFilePath(string path) {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string full;
            try { full = Path.GetFullPath(path.Trim()); } catch { full = path.Trim(); }
            try {
                var sb = new System.Text.StringBuilder(Math.Max(260, full.Length + 64));
                uint len = GetLongPathName(full, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity) return sb.ToString();
                if (len >= sb.Capacity) {
                    sb = new System.Text.StringBuilder((int)len + 4);
                    if (GetLongPathName(full, sb, (uint)sb.Capacity) > 0) return sb.ToString();
                }
            } catch { }
            return full;
        }

        // 供测试指定单一 COM 引擎（如 Excel.Application）验证后台写入；生产环境恒为 null
        internal static string ForceProgIdForTest = null;

        sealed class ComEngine {
            public readonly string DisplayName;
            public readonly string ProgId;
            public readonly string ProcessName;
            public readonly bool SingleInstanceRisk;

            public ComEngine(string displayName, string progId, string processName, bool singleInstanceRisk) {
                DisplayName = displayName;
                ProgId = progId;
                ProcessName = processName;
                SingleInstanceRisk = singleInstanceRisk;
            }
        }

        static readonly ComEngine EngineExcel = new ComEngine("Excel", "Excel.Application", "EXCEL", false);
        static readonly ComEngine EngineWpsKet = new ComEngine("WPS 表格", "KET.Application", "et", true);
        static readonly ComEngine EngineWpsEt = new ComEngine("WPS 表格(ET)", "ET.Application", "et", true);

        static ComEngine[] OrderedEngines() {
            if (!string.IsNullOrWhiteSpace(ForceProgIdForTest)) {
                string forced = ForceProgIdForTest.Trim();
                if (string.Equals(forced, EngineExcel.ProgId, StringComparison.OrdinalIgnoreCase)) return new[] { EngineExcel };
                if (string.Equals(forced, EngineWpsKet.ProgId, StringComparison.OrdinalIgnoreCase)) return new[] { EngineWpsKet };
                if (string.Equals(forced, EngineWpsEt.ProgId, StringComparison.OrdinalIgnoreCase)) return new[] { EngineWpsEt };
                return new[] { new ComEngine(forced, forced, "", true) };
            }
            return LineupExcelComReader.PrefersWpsByDefault()
                ? new[] { EngineWpsKet, EngineWpsEt, EngineExcel }
                : new[] { EngineExcel, EngineWpsKet, EngineWpsEt };
        }

        public static LineupEmbedResult EmbedCadPages(LineupEmbedRequest request) {
            if (request == null) throw new ArgumentNullException("request");
            if (request.Project == null) throw new ArgumentNullException("request.Project");
            if (string.IsNullOrWhiteSpace(request.WorkbookPath) || !File.Exists(request.WorkbookPath))
                throw new FileNotFoundException("找不到目标 Lineup Excel 工作簿。", request.WorkbookPath);

            string fullPath = NormalizeFilePath(request.WorkbookPath);
            var pages = SelectTargetPages(request.Project, request.PageIndices);
            if (pages.Count == 0) throw new InvalidOperationException("请先至少选择一页 CAD 位置图再嵌入原表格。");

            return RunWithWatchdog(ComWriteTimeoutMs, ownedPid => EmbedCore(fullPath, request, pages, ownedPid));
        }

        public static LineupRollbackResult RollbackBatch(LineupEmbedBatch batch) {
            if (batch == null || string.IsNullOrWhiteSpace(batch.WorkbookPath))
                throw new InvalidOperationException("当前没有可撤回的嵌入记录。");
            if (!File.Exists(batch.WorkbookPath))
                throw new FileNotFoundException("找不到原 Lineup 工作簿，无法撤回。", batch.WorkbookPath);

            string fullPath = NormalizeFilePath(batch.WorkbookPath);
            return RunWithWatchdog(ComWriteTimeoutMs, ownedPid => RollbackCore(fullPath, batch, ownedPid));
        }

        static List<LineupCadPage> SelectTargetPages(LineupProject p, List<int> indices) {
            var res = new List<LineupCadPage>();
            if (p == null || p.CadPages == null || p.CadPages.Count == 0) return res;
            if (indices == null || indices.Count == 0) {
                for (int i = 0; i < p.CadPages.Count; i++) if (p.CadPages[i] != null) res.Add(p.CadPages[i].Copy());
                return res;
            }
            foreach (int i in indices.Distinct().OrderBy(x => x)) {
                if (i >= 0 && i < p.CadPages.Count && p.CadPages[i] != null) res.Add(p.CadPages[i].Copy());
            }
            return res;
        }

        static T RunWithWatchdog<T>(int timeoutMs, Func<int[], T> work) {
            T result = default(T);
            Exception workerError = null;
            int[] ownedSpawnedPid = new int[1];

            var worker = new Thread(() => {
                try {
                    result = work(ownedSpawnedPid);
                } catch (Exception ex) {
                    workerError = ex;
                } finally {
                    ReleaseComGarbage();
                }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();

            if (!worker.Join(timeoutMs)) {
                int pid = Thread.VolatileRead(ref ownedSpawnedPid[0]);
                if (pid > 0) {
                    SafeKillProcess(pid);
                    worker.Join(2000);
                }
                throw new TimeoutException("写入工作簿超时（可能 WPS / Excel 正在编辑单元格或弹出了提示框）。请确认表格未处于单元格输入状态后重试。");
            }
            if (workerError != null) throw workerError;
            return result;
        }

        // ==================== 会话连接（优先直连已打开的工作簿，否则拉起后台引擎） ====================
        sealed class ComWorkbookSession : IDisposable {
            public ComEngine Engine;
            public object App;
            public object Workbooks;
            public object Workbook;
            public bool OwnServer;
            public bool SpawnedNewProc;
            public int ExactPid;
            public bool OpenedByUs;
            public bool WasAlreadyOpen;
            object prevAlerts, prevEvents, prevAutoSec, prevAskLinks, prevScreenUpdating;
            bool alertsChanged, eventsChanged, autoSecChanged, askLinksChanged, screenChanged;

            public void SuppressUiDuringWrite() {
                if (App == null) return;
                try { prevScreenUpdating = GetProp(App, "ScreenUpdating"); SetProp(App, "ScreenUpdating", false); screenChanged = true; } catch { }
                try { prevAlerts = GetProp(App, "DisplayAlerts"); SetProp(App, "DisplayAlerts", false); alertsChanged = true; } catch { }
                try { prevEvents = GetProp(App, "EnableEvents"); SetProp(App, "EnableEvents", false); eventsChanged = true; } catch { }
            }

            public void SuppressOpenPrompts() {
                if (App == null) return;
                try { prevAutoSec = GetProp(App, "AutomationSecurity"); SetProp(App, "AutomationSecurity", MsoAutomationSecurityForceDisable); autoSecChanged = true; } catch { }
                try { prevAskLinks = GetProp(App, "AskToUpdateLinks"); SetProp(App, "AskToUpdateLinks", false); askLinksChanged = true; } catch { }
                SuppressUiDuringWrite();
            }

            public void RestoreAppFlags() {
                if (App == null) return;
                if (screenChanged) { TrySetProp(App, "ScreenUpdating", prevScreenUpdating ?? (object)true); screenChanged = false; }
                if (alertsChanged) { TrySetProp(App, "DisplayAlerts", prevAlerts ?? (object)true); alertsChanged = false; }
                if (eventsChanged) { TrySetProp(App, "EnableEvents", prevEvents ?? (object)true); eventsChanged = false; }
                if (autoSecChanged) { if (prevAutoSec != null) TrySetProp(App, "AutomationSecurity", prevAutoSec); autoSecChanged = false; }
                if (askLinksChanged) { if (prevAskLinks != null) TrySetProp(App, "AskToUpdateLinks", prevAskLinks); askLinksChanged = false; }
            }

            public void Dispose() {
                bool closeSucceeded = true;
                if (Workbook != null) {
                    if (OpenedByUs) {
                        closeSucceeded = CloseWorkbookWithRetry(Workbook, false);
                    }
                    Release(Workbook, OwnServer);
                    Workbook = null;
                }
                if (App != null && !OwnServer) {
                    RestoreAppFlags();
                }
                int remainingWbs = Workbooks != null ? SafeCount(Workbooks) : 0;
                Release(Workbooks, OwnServer);
                Workbooks = null;
                if (App != null && OwnServer && (remainingWbs == 0 || !closeSucceeded)) {
                    bool quitOk = false;
                    try { Call(App, "Quit"); quitOk = true; } catch { }
                    Release(App, true);
                    App = null;
                    if (!quitOk && SpawnedNewProc && ExactPid > 0) SafeKillProcess(ExactPid);
                } else {
                    Release(App, false);
                    App = null;
                }
            }
        }

        static InvalidOperationException BuildBusyEditingWriteException(string fullPath, string engineName) {
            string file = string.IsNullOrEmpty(fullPath) ? "目标工作簿" : Path.GetFileName(fullPath);
            string host = string.IsNullOrWhiteSpace(engineName) ? "Excel / WPS" : engineName;
            return new InvalidOperationException(
                "「" + file + "」当前正在 " + host + " 中编辑单元格或有未关闭的弹窗，无法写入。请先在表格窗口中按 Enter 或 Esc 退出编辑状态后重试。");
        }

        // 通过 Windows Running Object Table (ROT) 按文件 Moniker 精确直连已打开的工作簿：
        // 彻底解决 WPS 与 Microsoft Excel 并存（WPS 接管 Excel.Application ROT 槽位）或多 Excel 进程并存时
        // Marshal.GetActiveObject 仅能查到首个实例、漏查目标打开窗口的问题，且绝不额外拉起任何新表格进程。
        static ComWorkbookSession TryAttachOpenWorkbookFromRot(string fullPath) {
            string normTarget = NormalizeFilePath(fullPath);
            IRunningObjectTable rot = null;
            IEnumMoniker enumMon = null;
            IBindCtx ctx = null;
            try {
                if (GetRunningObjectTable(0, out rot) != 0 || rot == null) return null;
                if (CreateBindCtx(0, out ctx) != 0 || ctx == null) return null;
                rot.EnumRunning(out enumMon);
                if (enumMon == null) return null;

                var mons = new IMoniker[1];
                while (enumMon.Next(1, mons, IntPtr.Zero) == 0 && mons[0] != null) {
                    IMoniker mon = mons[0];
                    mons[0] = null;
                    object obj = null;
                    object app = null;
                    object wbs = null;
                    string hostDisplayName = "";
                    try {
                        string displayName;
                        mon.GetDisplayName(ctx, null, out displayName);
                        if (string.IsNullOrWhiteSpace(displayName) || displayName.StartsWith("!", StringComparison.Ordinal)) continue;
                        if (!Path.IsPathRooted(displayName)) continue;
                        string norm = NormalizeFilePath(displayName);
                        if (!string.Equals(norm, normTarget, StringComparison.OrdinalIgnoreCase)) continue;

                        if (rot.GetObject(mon, out obj) != 0 || obj == null) continue;
                        // 确认该 ROT 对象确实是 Excel / WPS Workbook（具备 Worksheets 与 Application 属性）
                        object wsCheck = null;
                        try {
                            wsCheck = GetPropWithRetry(obj, "Worksheets");
                        } catch (Exception wsEx) {
                            if (LineupExcelComReader.IsRpcBusyException(wsEx)) throw BuildBusyEditingWriteException(fullPath, "");
                            wsCheck = null;
                        }
                        if (wsCheck == null) continue;
                        Release(wsCheck, false);

                        app = GetPropWithRetry(obj, "Application");
                        if (app == null) continue;
                        int hostPid;
                        bool isWps = LineupExcelComReader.DetectHostEngine(app, out hostDisplayName, out hostPid);
                        var eng = isWps ? EngineWpsKet : EngineExcel;

                        wbs = GetPropWithRetry(app, "Workbooks");

                        bool isRo = false;
                        try { object ro = GetPropWithRetry(obj, "ReadOnly"); if (ro is bool) isRo = (bool)ro; }
                        catch (Exception roEx) { if (LineupExcelComReader.IsRpcBusyException(roEx)) throw BuildBusyEditingWriteException(fullPath, hostDisplayName); }
                        if (isRo) {
                            throw new InvalidOperationException("「" + Path.GetFileName(fullPath) + "」当前在 " + eng.DisplayName + " 中以只读方式打开，无法写入。请以可编辑模式重新打开后再试。");
                        }

                        var sess = new ComWorkbookSession {
                            Engine = eng,
                            App = app,
                            Workbooks = wbs,
                            Workbook = obj,
                            OwnServer = false,
                            OpenedByUs = false,
                            WasAlreadyOpen = true
                        };
                        app = null; wbs = null; obj = null;
                        return sess;
                    } catch (InvalidOperationException) {
                        throw;
                    } catch (Exception ex) {
                        if (LineupExcelComReader.IsRpcBusyException(ex)) throw BuildBusyEditingWriteException(fullPath, hostDisplayName);
                    } finally {
                        Release(wbs, false);
                        Release(app, false);
                        Release(obj, false);
                        Release(mon, false);
                    }
                }
            } catch (InvalidOperationException) {
                throw;
            } catch {
            } finally {
                Release(enumMon, false);
                Release(ctx, false);
                Release(rot, false);
            }
            return null;
        }

        static ComWorkbookSession OpenSession(string fullPath, int[] ownedSpawnedPid) {
            var engines = OrderedEngines();

            // 1a. 先通过 ROT 文件 Moniker 精确直连已打开的工作簿（跨所有 Excel / WPS 实例，不受 ProgID 劫持影响）
            var rotSession = TryAttachOpenWorkbookFromRot(fullPath);
            if (rotSession != null) return rotSession;

            // 1b. 兜底扫描通过 GetActiveObject 暴露的运行中表格实例（兼容部分不注册文件 Moniker 的 WPS 版本）
            foreach (var engine in engines) {
                object activeApp = null;
                try { activeApp = Marshal.GetActiveObject(engine.ProgId); } catch { activeApp = null; }
                if (activeApp == null) continue;
                object wbs = null;
                object found = null;
                string actualDisplay = engine.DisplayName;
                try {
                    int activePid;
                    bool actualIsWps = LineupExcelComReader.DetectHostEngine(activeApp, out actualDisplay, out activePid);
                    var actualEngine = actualIsWps ? EngineWpsKet : EngineExcel;

                    wbs = GetPropWithRetry(activeApp, "Workbooks");
                    int cnt = SafeCount(wbs);
                    found = cnt > 0 ? FindAlreadyOpenWorkbook(wbs, cnt, fullPath) : null;
                    if (found != null) {
                        bool isRo = false;
                        try { object ro = GetPropWithRetry(found, "ReadOnly"); if (ro is bool) isRo = (bool)ro; }
                        catch (Exception roEx) { if (LineupExcelComReader.IsRpcBusyException(roEx)) throw BuildBusyEditingWriteException(fullPath, actualDisplay); }
                        if (isRo) {
                            throw new InvalidOperationException("「" + Path.GetFileName(fullPath) + "」当前在 " + actualEngine.DisplayName + " 中以只读方式打开，无法写入。请以可编辑模式重新打开后再试。");
                        }
                        var sess = new ComWorkbookSession {
                            Engine = actualEngine,
                            App = activeApp,
                            Workbooks = wbs,
                            Workbook = found,
                            OwnServer = false,
                            OpenedByUs = false,
                            WasAlreadyOpen = true
                        };
                        activeApp = null; wbs = null; found = null;
                        return sess;
                    }
                } catch (InvalidOperationException) {
                    throw;
                } catch {
                    // 非目标运行实例处于繁忙或不可访问状态时继续探测其他引擎，避免无关窗口拖垮本次写入
                } finally {
                    Release(found, false);
                    Release(wbs, false);
                    Release(activeApp, false);
                }
            }

            // 2. 未在运行实例中找到时，按默认优先顺序尝试拉起表格引擎并读写打开
            var errors = new List<string>();
            int available = 0;
            foreach (var engine in engines) {
                Type comType = Type.GetTypeFromProgID(engine.ProgId);
                if (comType == null) continue;
                available++;

                var beforePids = SnapshotSpreadsheetProcessIds();
                var sess = new ComWorkbookSession { Engine = engine };
                try {
                    sess.App = Activator.CreateInstance(comType);
                    string actualDisplay;
                    int actualPid;
                    bool actualIsWps = LineupExcelComReader.DetectHostEngine(sess.App, out actualDisplay, out actualPid);
                    sess.Engine = actualIsWps ? EngineWpsKet : EngineExcel;
                    bool effectiveSingleInstanceRisk = engine.SingleInstanceRisk || actualIsWps;
                    sess.ExactPid = actualPid;
                    if (sess.ExactPid > 0) {
                        sess.SpawnedNewProc = !beforePids.Contains(sess.ExactPid);
                    } else {
                        var afterPids = SnapshotSpreadsheetProcessIds();
                        afterPids.ExceptWith(beforePids);
                        if (afterPids.Count == 1) {
                            sess.ExactPid = afterPids.First();
                            sess.SpawnedNewProc = true;
                        }
                    }

                    sess.Workbooks = GetPropWithRetry(sess.App, "Workbooks");
                    int initialWbCount = SafeCount(sess.Workbooks);
                    bool wasVisible = false;
                    try { object vis = GetPropWithRetry(sess.App, "Visible"); if (vis is bool) wasVisible = (bool)vis; } catch { }

                    sess.OwnServer = effectiveSingleInstanceRisk
                        ? (initialWbCount == 0 && (sess.SpawnedNewProc || !wasVisible))
                        : (initialWbCount == 0);

                    if (sess.OwnServer && sess.ExactPid > 0 && ownedSpawnedPid != null) {
                        Thread.VolatileWrite(ref ownedSpawnedPid[0], sess.ExactPid);
                    }

                    // 再次检查（WPS CreateInstance 可能复用到用户已有进程）
                    if (initialWbCount > 0) {
                        sess.Workbook = FindAlreadyOpenWorkbook(sess.Workbooks, initialWbCount, fullPath);
                        if (sess.Workbook != null) {
                            bool isRo = false;
                            try { object ro = GetPropWithRetry(sess.Workbook, "ReadOnly"); if (ro is bool) isRo = (bool)ro; } catch { }
                            if (isRo) throw new InvalidOperationException("「" + Path.GetFileName(fullPath) + "」当前处于只读状态，无法写入。");
                            sess.WasAlreadyOpen = true;
                            sess.OpenedByUs = false;
                            return sess;
                        }
                    }

                    if (sess.OwnServer) {
                        TrySetProp(sess.App, "Visible", false);
                    }
                    sess.SuppressOpenPrompts();
                    sess.Workbook = OpenReadWriteWithRetry(sess.Workbooks, fullPath);
                    sess.OpenedByUs = true;
                    sess.WasAlreadyOpen = false;

                    bool openedRo = false;
                    try { object ro = GetPropWithRetry(sess.Workbook, "ReadOnly"); if (ro is bool) openedRo = (bool)ro; } catch { }
                    if (openedRo) {
                        throw new InvalidOperationException("「" + Path.GetFileName(fullPath) + "」当前为只读或已被其他程序独占锁定，无法保存写入。");
                    }
                    return sess;
                } catch (InvalidOperationException) {
                    sess.Dispose();
                    throw;
                } catch (Exception ex) {
                    string errEngine = sess.Engine != null ? sess.Engine.DisplayName : engine.DisplayName;
                    sess.Dispose();
                    errors.Add(errEngine + "：" + CleanError(ex));
                }
            }

            string detail = available == 0
                ? "本机未检测到可用的 Excel 或 WPS 表格组件"
                : string.Join("；", errors.ToArray());
            throw new InvalidDataException("无法通过本机 Excel / WPS 打开目标 Lineup 表格进行嵌入（" + detail + "）。");
        }

        // ==================== 核心嵌入实现 ====================
        static LineupEmbedResult EmbedCore(string fullPath, LineupEmbedRequest req, List<LineupCadPage> pages, int[] ownedSpawnedPid) {
            using (var sess = OpenSession(fullPath, ownedSpawnedPid)) {
                var result = new LineupEmbedResult {
                    WorkbookPath = fullPath,
                    EngineName = sess.Engine.DisplayName,
                    WasAlreadyOpen = sess.WasAlreadyOpen
                };

                // 原表未打开（后台直接改磁盘原文件）时，先通过本机表格 SaveCopyAs 保留同扩展名加密备份
                if (!sess.WasAlreadyOpen) {
                    string bakPath = BuildBackupPath(fullPath);
                    try {
                        Call(sess.Workbook, "SaveCopyAs", bakPath);
                        result.BackupPath = bakPath;
                    } catch {
                        // 某些旧版 WPS SaveCopyAs 受限时继续写入（不阻断主流程）
                        result.BackupPath = "";
                    }
                } else {
                    sess.SuppressUiDuringWrite();
                }

                object sheets = null;
                object bomWs = null;
                object cadWs = null;
                try {
                    sheets = GetProp(sess.Workbook, "Worksheets");
                    int sheetCount = SafeCount(sheets);
                    if (sheetCount <= 0) throw new InvalidDataException("目标工作簿中没有任何工作表。");

                    var sheetNames = ReadSheetNames(sheets, sheetCount);

                    // 1. 定位原表真实 BOM 页签并扫描「SK编号 -> 行号」与列映射（兼容改名页签，自动顺序探测）
                    var bomCandidates = LineupXlsxReader.CandidateBomSheetOrder(sheetNames);
                    int bomIdx = bomCandidates.Count > 0 ? bomCandidates[0] : -1;
                    LineupBomSheetRef bomRef = null;
                    foreach (int candIdx in bomCandidates) {
                        if (candIdx < 0 || candIdx >= sheetCount) continue;
                        try {
                            bomWs = GetIndexed(sheets, "Item", candIdx + 1);
                            var candidateRef = ScanBomSheetRef(bomWs, sheetNames[candIdx]);
                            if (candidateRef != null && candidateRef.RowByNumber != null && candidateRef.RowByNumber.Count > 0) {
                                bomRef = candidateRef;
                                bomIdx = candIdx;
                                break;
                            }
                        } catch {
                        } finally {
                            Release(bomWs, false);
                            bomWs = null;
                        }
                    }

                    // 2. 定位或新建「LineUP第三版_CAD」工作表
                    int cadIdx = LineupXlsxReader.PickCadSheetIndex(sheetNames);
                    bool createdNewSheet = false;
                    if (cadIdx >= 0 && cadIdx < sheetCount) {
                        cadWs = GetIndexed(sheets, "Item", cadIdx + 1);
                        result.SheetName = sheetNames[cadIdx];
                    } else {
                        object afterSheet = null;
                        try {
                            int afterPos = bomIdx >= 0 ? (bomIdx + 1) : sheetCount;
                            afterSheet = GetIndexed(sheets, "Item", afterPos);
                            cadWs = Call(sheets, "Add", Type.Missing, afterSheet);
                        } finally {
                            Release(afterSheet, false);
                        }
                        TrySetProp(cadWs, "Name", "LineUP第三版_CAD");
                        result.SheetName = Convert.ToString(GetProp(cadWs, "Name")) ?? "LineUP第三版_CAD";
                        createdNewSheet = true;
                    }

                    // 3. 若用户选择“原地更新上次嵌入的页”，先精确删除上次批次（确保扫描原表旧号时不会误把自己上次的号当成原表已有号）
                    if (req.Mode == LineupEmbedMode.UpdateLastBatch && req.PreviousBatch != null
                        && !string.IsNullOrWhiteSpace(req.PreviousBatch.BatchTag)) {
                        int dShp, dRows;
                        DeleteBatchFromWorksheet(cadWs, req.PreviousBatch, out dShp, out dRows);
                    }

                    // 4. 扫描原「LineUP第三版_CAD」页签：判断是否纯空白模板、统计已有 SK 编号、计算安全追加起始行
                    HashSet<string> existingCadNumbers;
                    bool isBlankTemplate;
                    int appendStartRow;
                    InspectCadWorksheet(cadWs, createdNewSheet, out existingCadNumbers, out isBlankTemplate, out appendStartRow);
                    result.ReplacedBlankTemplate = isBlankTemplate;

                    // 5. 构造项目记录索引 + 静默剔除原表旧图已标编号，准备待嵌入图页
                    var p = req.Project;
                    var byId = new Dictionary<string, LineupRecord>(StringComparer.Ordinal);
                    var byNum = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
                    foreach (var r in p.Records ?? new List<LineupRecord>()) {
                        if (r == null) continue;
                        if (!string.IsNullOrEmpty(r.Id) && !byId.ContainsKey(r.Id)) byId[r.Id] = r;
                        string k = (r.Number ?? "").Trim();
                        if (k.Length > 0 && !byNum.ContainsKey(k)) byNum[k] = r;
                    }

                    var effectivePages = new List<LineupCadPage>();
                    var seenBatchNumbers = req.SkipExistingNumbersInTarget
                        ? new HashSet<string>(existingCadNumbers, StringComparer.OrdinalIgnoreCase)
                        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var pg in pages) {
                        int origCount = pg.Points == null ? 0 : pg.Points.Count;
                        LineupCadPage filtered;
                        if (req.SkipExistingNumbersInTarget) {
                            List<string> skipped;
                            filtered = LineupWorkflowOps.FilterPageForExistingNumbers(pg, byId, seenBatchNumbers, out skipped);
                            if (skipped.Count > 0) {
                                result.SkippedExistingNumbersCount += skipped.Count;
                                foreach (var sn in skipped) {
                                    if (result.SkippedExistingNumbersSample.Count < 8 && !result.SkippedExistingNumbersSample.Contains(sn))
                                        result.SkippedExistingNumbersSample.Add(sn);
                                }
                            }
                            if (origCount > 0 && (filtered.Points == null || filtered.Points.Count == 0)) {
                                result.PagesSkippedAllExisting++;
                                continue;
                            }
                            if (filtered.Points != null) {
                                foreach (var pt in filtered.Points) {
                                    string pn = LineupWorkflowOps.ResolvePointNumber(pt, byId);
                                    if (pn.Length > 0) seenBatchNumbers.Add(pn);
                                }
                            }
                        } else {
                            filtered = pg.Copy();
                        }
                        effectivePages.Add(filtered);
                    }

                    if (effectivePages.Count == 0) {
                        throw new InvalidOperationException(
                            "本次选择的图页中所有编号（共 " + result.SkippedExistingNumbersCount + " 个）均已在原表「" + result.SheetName + "」里标注过，无需重复嵌入。");
                    }

                    // 6. 若是纯空白模板或新建页签：清理空白占位、套用模板标准 12 列宽与隐藏网格线
                    if (isBlankTemplate) {
                        ClearBlankCadArea(cadWs, Math.Max(appendStartRow, 50));
                        ApplyStandardCadColumnWidths(cadWs);
                        appendStartRow = 1;
                    }

                    // 7. 逐页写出标题、画布框、公式联动标注行、高清底图与红色实心箭头（全部打上本次 BatchTag）
                    string batchTag = "TG_CAD_" + DateTime.Now.ToString("yyyyMMddHHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 4);
                    string assetsDir = !string.IsNullOrWhiteSpace(req.CadAssetsDir)
                        ? req.CadAssetsDir
                        : LineupProject.CadAssetsDir(p.AssemblyFile);
                    string projCode = (p.ProjectCode ?? "").Trim();
                    string station = !string.IsNullOrWhiteSpace(p.StationCode) ? p.StationCode.Trim() : (p.NumberPrefix ?? "").Trim();
                    string defLine = (p.LineCode ?? "").Trim();

                    int batchStartRow = appendStartRow;
                    int curRow = appendStartRow;
                    int arrowSeq = 0;
                    var embeddedNames = new List<string>();

                    for (int pi = 0; pi < effectivePages.Count; pi++) {
                        var page = effectivePages[pi];
                        var plan = LineupCadLayout.Solve(page, curRow, byId, byNum, bomRef != null ? bomRef.RowByNumber : null);
                        if (curRow > 1) {
                            TryAddHorizontalPageBreak(cadWs, curRow);
                        }

                        int writtenCallouts, writtenArrows;
                        WriteSingleCadPage(
                            cadWs, plan, bomRef,
                            projCode, station, defLine,
                            assetsDir, batchTag, pi + 1,
                            ref arrowSeq, out writtenCallouts, out writtenArrows);

                        result.PagesEmbedded++;
                        result.CalloutsWritten += writtenCallouts;
                        result.ArrowsWritten += writtenArrows;
                        embeddedNames.Add(string.IsNullOrWhiteSpace(page.Name) ? ("图页" + (pi + 1)) : page.Name.Trim());
                        curRow = plan.DataEndRow + 1;
                    }

                    int batchEndRow = curRow - 1;
                    result.Batch = new LineupEmbedBatch {
                        WorkbookPath = fullPath,
                        SheetName = result.SheetName,
                        BatchTag = batchTag,
                        StartRow = batchStartRow,
                        EndRow = batchEndRow,
                        ReplacedBlankTemplate = isBlankTemplate,
                        EmbeddedPageNames = embeddedNames,
                        EmbeddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    };

                    if (isBlankTemplate) {
                        TryHideGridlinesOnSheet(sess.App, cadWs);
                    }

                    if (sess.WasAlreadyOpen) {
                        // 原表正在窗口里开着：切到「LineUP第三版_CAD」并定位到刚追加的首行，不强制保存
                        try {
                            Call(cadWs, "Activate");
                            object topCell = null;
                            try {
                                topCell = GetIndexed(cadWs, "Range", "A" + batchStartRow);
                                Call(topCell, "Select");
                            } finally { Release(topCell, false); }
                            object win = null;
                            try {
                                win = GetProp(sess.App, "ActiveWindow");
                                if (win != null) TrySetProp(win, "ScrollRow", Math.Max(1, batchStartRow));
                            } finally { Release(win, false); }
                        } catch { }
                        result.SavedToDisk = false;
                    } else {
                        SaveWorkbookWithRetry(sess.Workbook);
                        result.SavedToDisk = true;
                    }

                    return result;
                } finally {
                    Release(bomWs, false);
                    Release(cadWs, false);
                    Release(sheets, false);
                    if (sess.WasAlreadyOpen) sess.RestoreAppFlags();
                }
            }
        }

        // ==================== 核心一键撤回实现 ====================
        static LineupRollbackResult RollbackCore(string fullPath, LineupEmbedBatch batch, int[] ownedSpawnedPid) {
            using (var sess = OpenSession(fullPath, ownedSpawnedPid)) {
                if (sess.WasAlreadyOpen) sess.SuppressUiDuringWrite();

                object sheets = null;
                object cadWs = null;
                try {
                    sheets = GetProp(sess.Workbook, "Worksheets");
                    int sheetCount = SafeCount(sheets);
                    if (sheetCount <= 0) throw new InvalidDataException("工作簿中没有找到工作表。");
                    var sheetNames = ReadSheetNames(sheets, sheetCount);

                    int targetIdx = -1;
                    if (!string.IsNullOrWhiteSpace(batch.SheetName)) {
                        for (int i = 0; i < sheetNames.Count; i++) {
                            if (string.Equals(sheetNames[i], batch.SheetName, StringComparison.OrdinalIgnoreCase)) {
                                targetIdx = i;
                                break;
                            }
                        }
                    }
                    if (targetIdx < 0) targetIdx = LineupXlsxReader.PickCadSheetIndex(sheetNames);
                    if (targetIdx < 0) throw new InvalidOperationException("未在原表格中找到「" + (batch.SheetName ?? "LineUP第三版_CAD") + "」页签。");

                    cadWs = GetIndexed(sheets, "Item", targetIdx + 1);
                    int delShapes, delRows;
                    DeleteBatchFromWorksheet(cadWs, batch, out delShapes, out delRows);

                    bool saved = false;
                    if (!sess.WasAlreadyOpen) {
                        SaveWorkbookWithRetry(sess.Workbook);
                        saved = true;
                    } else {
                        try { Call(cadWs, "Activate"); } catch { }
                    }

                    return new LineupRollbackResult {
                        WorkbookPath = fullPath,
                        SheetName = sheetNames[targetIdx],
                        EngineName = sess.Engine.DisplayName,
                        WasAlreadyOpen = sess.WasAlreadyOpen,
                        SavedToDisk = saved,
                        DeletedShapes = delShapes,
                        DeletedRows = delRows
                    };
                } finally {
                    Release(cadWs, false);
                    Release(sheets, false);
                    if (sess.WasAlreadyOpen) sess.RestoreAppFlags();
                }
            }
        }

        static void DeleteBatchFromWorksheet(object cadWs, LineupEmbedBatch batch, out int deletedShapes, out int deletedRows) {
            deletedShapes = 0;
            deletedRows = 0;
            if (cadWs == null || batch == null) return;

            int minShapeRow = int.MaxValue;
            int maxShapeRow = 0;

            // 1. 先精确删除带本次 BatchTag 前缀的全部图片与箭头（倒序遍历避免索引偏移）
            if (!string.IsNullOrWhiteSpace(batch.BatchTag)) {
                object shapes = null;
                try {
                    shapes = GetProp(cadWs, "Shapes");
                    int count = SafeCount(shapes);
                    for (int i = count; i >= 1; i--) {
                        object shp = null;
                        try {
                            shp = GetIndexed(shapes, "Item", i);
                            string name = Convert.ToString(GetProp(shp, "Name")) ?? "";
                            if (!name.StartsWith(batch.BatchTag, StringComparison.OrdinalIgnoreCase)) continue;

                            // 顺便记录形状所在行，防止用户之前在上方插删过行导致 StartRow 轻微偏移
                            try {
                                object tl = GetProp(shp, "TopLeftCell");
                                if (tl != null) {
                                    int r = Convert.ToInt32(GetProp(tl, "Row"));
                                    if (r > 0 && r < minShapeRow) minShapeRow = r;
                                    Release(tl, false);
                                }
                                object br = GetProp(shp, "BottomRightCell");
                                if (br != null) {
                                    int r = Convert.ToInt32(GetProp(br, "Row"));
                                    if (r > maxShapeRow) maxShapeRow = r;
                                    Release(br, false);
                                }
                            } catch { }

                            Call(shp, "Delete");
                            deletedShapes++;
                        } catch {
                        } finally {
                            Release(shp, false);
                        }
                    }
                } finally {
                    Release(shapes, false);
                }
            }

            // 2. 定位并删除本次批次写入的行区间（若上方被插/删过行，先做页眉锚点验证避免误删用户其他行）
            int rowCount = batch.EndRow - batch.StartRow + 1;
            if (batch.StartRow < 1 || rowCount <= 0) return;

            int resolvedStart = ResolveBatchStartRow(cadWs, batch, minShapeRow);
            if (resolvedStart < 1) return;
            int resolvedEnd = resolvedStart + rowCount - 1;

            // 清除本次批次行区间内的所有手动分页符（含多页之间的分页符）
            TryRemoveHorizontalPageBreaksInRange(cadWs, resolvedStart, resolvedEnd);

            object rng = null;
            object entireRow = null;
            try {
                rng = GetIndexed(cadWs, "Range", "A" + resolvedStart + ":A" + resolvedEnd);
                entireRow = GetProp(rng, "EntireRow");
                Call(entireRow, "Delete");
                deletedRows = rowCount;
            } finally {
                Release(entireRow, false);
                Release(rng, false);
            }

            // WPS/Excel 写相邻下一页表头时会接管上一页底行与本页首行的共享边框（写到本页 Top 上）；
            // 整行删除本页后，若上一页末行仍是画布框（D 列有左框且 I 列有右框），补回上一页底边线使其完好如初
            if (resolvedStart > 1) {
                int prevRow = resolvedStart - 1;
                if (HasBorderEdge(cadWs, "D" + prevRow, XlEdgeLeft) && HasBorderEdge(cadWs, "I" + prevRow, XlEdgeRight)) {
                    RestoreRowBottomBorder(cadWs, "D" + prevRow + ":I" + prevRow, XlMedium);
                    if (HasBorderEdge(cadWs, "A" + prevRow, XlEdgeLeft))
                        RestoreRowBottomBorder(cadWs, "A" + prevRow + ":C" + prevRow, XlThin);
                    if (HasBorderEdge(cadWs, "L" + prevRow, XlEdgeRight))
                        RestoreRowBottomBorder(cadWs, "J" + prevRow + ":L" + prevRow, XlThin);
                }
            }
        }

        static void RestoreRowBottomBorder(object ws, string addr, int weight) {
            object r = null;
            try {
                r = GetIndexed(ws, "Range", addr);
                SetBorder(r, XlEdgeBottom, XlContinuous, weight);
            } catch {
            } finally {
                Release(r, false);
            }
        }

        static int ResolveBatchStartRow(object cadWs, LineupEmbedBatch batch, int minShapeRow) {
            // 优先验证原记录的 StartRow 是否正是插件生成的插图标题行（D列=“插图区域”且 A列=“名称/描述”）
            if (IsPluginPageHeaderAt(cadWs, batch.StartRow, batch.EmbeddedPageNames, true)) return batch.StartRow;

            // 若用户在上方插入/删除了行，或手改了 H3 页名，根据刚找到的批次形状最小行向上回溯寻找标题行
            if (minShapeRow < int.MaxValue && minShapeRow >= 4) {
                for (int r = Math.Max(1, minShapeRow - 8); r <= minShapeRow; r++) {
                    if (IsPluginPageHeaderAt(cadWs, r, batch.EmbeddedPageNames, true)) return r;
                }
                for (int r = Math.Max(1, minShapeRow - 8); r <= minShapeRow; r++) {
                    if (IsPluginPageHeaderAt(cadWs, r, null, false)) return r;
                }
            }
            if (IsPluginPageHeaderAt(cadWs, batch.StartRow, null, false)) return batch.StartRow;
            return -1;
        }

        static bool IsPluginPageHeaderAt(object cadWs, int row, List<string> pageNames, bool checkPageName) {
            if (row < 1) return false;
            object rng = null;
            try {
                rng = GetIndexed(cadWs, "Range", "A" + row + ":I" + (row + 2));
                var grid = new SortedDictionary<int, Dictionary<int, string>>();
                FillGridFromRangeValue(GetProp(rng, "Value2"), row, 1, grid);
                Dictionary<int, string> r0;
                if (!grid.TryGetValue(row, out r0)) return false;
                string a0, d0;
                r0.TryGetValue(0, out a0);
                r0.TryGetValue(3, out d0);
                if (!string.Equals((a0 ?? "").Trim(), "名称/描述", StringComparison.Ordinal)) return false;
                if (!string.Equals((d0 ?? "").Trim(), "插图区域", StringComparison.Ordinal)) return false;
                if (checkPageName && pageNames != null && pageNames.Count > 0 && !string.IsNullOrWhiteSpace(pageNames[0])) {
                    Dictionary<int, string> r2;
                    string h2 = "";
                    if (grid.TryGetValue(row + 2, out r2)) r2.TryGetValue(7, out h2);
                    if (!string.Equals((h2 ?? "").Trim(), pageNames[0].Trim(), StringComparison.Ordinal)) return false;
                }
                return true;
            } catch {
                return false;
            } finally {
                Release(rng, false);
            }
        }

        // ==================== 扫描 BOM 与现有 CAD 页 ====================
        static LineupBomSheetRef ScanBomSheetRef(object bomWs, string sheetName) {
            object usedRange = null, usedRows = null, usedCols = null, readRange = null;
            try {
                usedRange = GetProp(bomWs, "UsedRange");
                if (usedRange == null) return null;
                int firstRow = Convert.ToInt32(GetProp(usedRange, "Row"));
                int firstCol = Convert.ToInt32(GetProp(usedRange, "Column"));
                usedRows = GetProp(usedRange, "Rows");
                usedCols = GetProp(usedRange, "Columns");
                int rowCount = Convert.ToInt32(GetProp(usedRows, "Count"));
                int colCount = Convert.ToInt32(GetProp(usedCols, "Count"));
                if (rowCount <= 0 || colCount <= 0 || firstCol > MaxBomCols) return null;

                int maxRow = Math.Min(firstRow + rowCount - 1, MaxBomRows);
                int maxCol = Math.Min(firstCol + colCount - 1, MaxBomCols);
                string addr = LineupWorkflowOps.ColLetters(firstCol) + firstRow + ":" + LineupWorkflowOps.ColLetters(maxCol) + maxRow;
                readRange = GetIndexed(bomWs, "Range", addr);

                var grid = new SortedDictionary<int, Dictionary<int, string>>();
                FillGridFromRangeValue(GetProp(readRange, "Value2"), firstRow, firstCol, grid);

                int headerRow = -1;
                int[] colMap = null;
                foreach (var kv in grid) {
                    var cand = LineupXlsxReader.TryMapBomHeaders(kv.Value);
                    if (cand != null) { headerRow = kv.Key; colMap = cand; break; }
                }
                if (colMap == null || colMap[0] < 0) return null;

                var bomRef = new LineupBomSheetRef {
                    SheetName = sheetName,
                    NumCol1 = colMap[0] + 1,
                    AddrCol1 = colMap[1] >= 0 ? (colMap[1] + 1) : 0,
                    DescCol1 = colMap[3] >= 0 ? (colMap[3] + 1) : 0
                };

                int numCol0 = colMap[0];
                foreach (var kv in grid) {
                    if (kv.Key <= headerRow) continue;
                    string num;
                    if (!kv.Value.TryGetValue(numCol0, out num) || string.IsNullOrWhiteSpace(num)) continue;
                    string clean = num.Trim();
                    if (LineupXlsxReader.IsSectionTitle(clean)) continue;
                    if (!bomRef.RowByNumber.ContainsKey(clean)) bomRef.RowByNumber[clean] = kv.Key;
                }
                return bomRef;
            } finally {
                Release(readRange, false);
                Release(usedCols, false);
                Release(usedRows, false);
                Release(usedRange, false);
            }
        }

        static void InspectCadWorksheet(
            object cadWs,
            bool createdNewSheet,
            out HashSet<string> existingNumbers,
            out bool isBlankTemplate,
            out int appendStartRow) {

            existingNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (createdNewSheet) {
                isBlankTemplate = true;
                appendStartRow = 1;
                return;
            }

            int lastNonEmptyRow = 0;
            int usedEndRow = 0;
            object usedRange = null, usedRows = null, usedCols = null, readRange = null;
            try {
                usedRange = GetProp(cadWs, "UsedRange");
                if (usedRange != null) {
                    int firstRow = Convert.ToInt32(GetProp(usedRange, "Row"));
                    int firstCol = Convert.ToInt32(GetProp(usedRange, "Column"));
                    usedRows = GetProp(usedRange, "Rows");
                    usedCols = GetProp(usedRange, "Columns");
                    int rowCount = Convert.ToInt32(GetProp(usedRows, "Count"));
                    int colCount = Convert.ToInt32(GetProp(usedCols, "Count"));
                    usedEndRow = Math.Min(firstRow + rowCount - 1, 10000);
                    int maxCol = Math.Min(Math.Max(firstCol + colCount - 1, 12), 16);

                    if (rowCount > 0 && colCount > 0 && usedEndRow >= firstRow && maxCol >= firstCol) {
                        string addr = LineupWorkflowOps.ColLetters(firstCol) + firstRow + ":" + LineupWorkflowOps.ColLetters(maxCol) + usedEndRow;
                        readRange = GetIndexed(cadWs, "Range", addr);
                        var grid = new SortedDictionary<int, Dictionary<int, string>>();
                        FillGridFromRangeValue(GetProp(readRange, "Value2"), firstRow, firstCol, grid);

                        foreach (var kv in grid) {
                            if (kv.Key > lastNonEmptyRow) lastNonEmptyRow = kv.Key;
                            // 扫描 C 列(0-based=2) 与 J 列(0-based=9) 中的已有 SK 编号
                            string leftNum, rightNum;
                            if (kv.Value.TryGetValue(2, out leftNum) && IsExistingCalloutNumber(leftNum))
                                existingNumbers.Add(leftNum.Trim());
                            if (kv.Value.TryGetValue(9, out rightNum) && IsExistingCalloutNumber(rightNum))
                                existingNumbers.Add(rightNum.Trim());
                        }
                    }
                }
            } finally {
                Release(readRange, false);
                Release(usedCols, false);
                Release(usedRows, false);
                Release(usedRange, false);
            }

            int shapeCount = 0;
            int lastShapeBottomRow = 0;
            object shapes = null;
            try {
                shapes = GetProp(cadWs, "Shapes");
                shapeCount = SafeCount(shapes);
                for (int i = 1; i <= shapeCount; i++) {
                    object shp = null, brCell = null;
                    try {
                        shp = GetIndexed(shapes, "Item", i);
                        brCell = GetProp(shp, "BottomRightCell");
                        if (brCell != null) {
                            int br = Convert.ToInt32(GetProp(brCell, "Row"));
                            if (br > lastShapeBottomRow) lastShapeBottomRow = br;
                        }
                    } catch {
                    } finally {
                        Release(brCell, false);
                        Release(shp, false);
                    }
                }
            } finally {
                Release(shapes, false);
            }

            // 纯空白模板判定：既没有插入过图片/箭头，也没有任何已标注的 SK 编号
            isBlankTemplate = (shapeCount == 0 && existingNumbers.Count == 0);
            if (isBlankTemplate) {
                appendStartRow = Math.Max(1, usedEndRow);
                return;
            }

            int contentBottom = Math.Max(lastNonEmptyRow, lastShapeBottomRow);
            // 若现有页在图片/文字下方仍有画布外框边线（WPS 在删除下方行后会收缩 UsedRange，
            // 不能用 usedEndRow 截断扫描上限），向下扫描最多 50 行以覆盖完整画布外框底边
            int frameScanLimit = Math.Min(10000, Math.Max(usedEndRow, contentBottom + 50));
            bool seenBottomEdge = false;
            int gapAfterBottom = 0;
            for (int r = contentBottom + 1; r <= frameScanLimit; r++) {
                bool hasBtm = HasBorderEdge(cadWs, "D" + r, XlEdgeBottom) || HasBorderEdge(cadWs, "I" + r, XlEdgeBottom);
                bool hasSide = HasBorderEdge(cadWs, "D" + r, XlEdgeLeft) || HasBorderEdge(cadWs, "I" + r, XlEdgeRight);
                if (hasBtm || hasSide) {
                    contentBottom = r;
                    if (hasBtm) { seenBottomEdge = true; gapAfterBottom = 0; }
                } else if (seenBottomEdge) {
                    gapAfterBottom++;
                    if (gapAfterBottom >= 3 && r > usedEndRow) break;
                }
            }
            appendStartRow = Math.Max(1, contentBottom + 1);
        }

        internal static bool IsExistingCalloutNumber(string raw) {
            return LineupWorkflowOps.IsExistingCalloutNumber(raw);
        }

        static bool HasBorderEdge(object ws, string cellRef, int edge) {
            object cell = null, borders = null, b = null;
            try {
                cell = GetIndexed(ws, "Range", cellRef);
                borders = GetProp(cell, "Borders");
                b = GetIndexed(borders, "Item", edge);
                object ls = GetProp(b, "LineStyle");
                if (ls == null) return false;
                int iv = Convert.ToInt32(ls);
                return iv != XlLineStyleNone && iv != 0;
            } catch {
                return false;
            } finally {
                Release(b, false);
                Release(borders, false);
                Release(cell, false);
            }
        }

        // ==================== 写出单页 LineUP第三版_CAD（与 LineupXlsxWriter 完全同风格） ====================
        static void WriteSingleCadPage(
            object cadWs,
            LineupCadPagePlan plan,
            LineupBomSheetRef bomRef,
            string projCode,
            string station,
            string defLine,
            string assetsDir,
            string batchTag,
            int pageSeq,
            ref int arrowSeq,
            out int writtenCallouts,
            out int writtenArrows) {

            writtenCallouts = 0;
            writtenArrows = 0;

            int r0 = plan.StartRow;
            int r1 = plan.StartRow + 1;
            int r2 = plan.StartRow + 2;
            int dStart = plan.DataStartRow;
            int dEnd = plan.DataEndRow;
            string lineCode = !string.IsNullOrWhiteSpace(plan.Page.LineCode) ? plan.Page.LineCode.Trim() : defLine;
            string pageName = string.IsNullOrWhiteSpace(plan.Page.Name) ? ("图页" + pageSeq) : plan.Page.Name.Trim();

            // 1. 统一设好行高与基础字体（先设行高，后续读取 Range.Top/Height 才是精准物理点坐标）
            SetRangeRowHeight(cadWs, r0, dEnd, LineupCadLayout.DataRowPt);
            StyleBasePageFont(cadWs, r0, dEnd);

            // 2. 顶部 3 行：左右白底粗体列头 + 中央 D..I 亮黄底粗黑框插图抬头块
            WriteHeaderBlock(cadWs, r0, r1, r2, projCode, station, lineCode, pageName);

            // 3. 清理目标数据区可能残留的合并单元格（如手工模板把 D4:I41 合并为贴图框），再写左右标注网格样式与中央画布外框
            TryUnMerge(cadWs, "A" + dStart + ":L" + dEnd);
            StyleCalloutColumns(cadWs, dStart, dEnd);

            // 4. 中央 D..I 纯白画布 + 四边中粗黑外框（后画以覆盖共享边线）
            StyleCanvasFrame(cadWs, dStart, dEnd);

            // 5. 写入左右标注行内容与公司标准公式（SK编号='BOM'!列行号，名称/描述 & IO点位=VLOOKUP）
            foreach (var co in plan.Callouts) {
                writtenCallouts++;
                WriteCalloutRow(cadWs, co, bomRef);
            }

            // 6. 读取真实单元格物理坐标（单位 Point），将高清底图等比居中嵌入 D..I 画布内，并绘制图→格红色箭头
            double areaLeft, areaTop, areaWidth, areaHeight;
            ReadRangeRect(cadWs, "D" + dStart + ":I" + dEnd, out areaLeft, out areaTop, out areaWidth, out areaHeight);

            double padPt = 10.0;
            double availW = Math.Max(40.0, areaWidth - padPt * 2.0);
            double availH = Math.Max(40.0, areaHeight - padPt * 2.0);
            double srcW = plan.Page.Width > 0 ? plan.Page.Width : 1600.0;
            double srcH = plan.Page.Height > 0 ? plan.Page.Height : 1000.0;

            string imgPath = "";
            if (!string.IsNullOrWhiteSpace(plan.Page.ImageFile)) {
                imgPath = Path.IsPathRooted(plan.Page.ImageFile)
                    ? plan.Page.ImageFile
                    : (!string.IsNullOrEmpty(assetsDir) ? Path.Combine(assetsDir, plan.Page.ImageFile) : plan.Page.ImageFile);
            }
            if (!string.IsNullOrEmpty(imgPath) && File.Exists(imgPath)) {
                try {
                    using (var img = System.Drawing.Image.FromFile(imgPath)) {
                        if (img.Width > 0 && img.Height > 0) { srcW = img.Width; srcH = img.Height; }
                    }
                } catch { }
            }

            double scale = Math.Min(availW / srcW, availH / srcH);
            double imgW = srcW * scale;
            double imgH = srcH * scale;
            double imgL = areaLeft + padPt + (availW - imgW) / 2.0;
            double imgT = areaTop + padPt + (availH - imgH) / 2.0;

            object shapes = null;
            try {
                shapes = GetProp(cadWs, "Shapes");

                if (!string.IsNullOrEmpty(imgPath) && File.Exists(imgPath)) {
                    object pic = null;
                    try {
                        pic = Call(shapes, "AddPicture", imgPath, 0, -1, (float)imgL, (float)imgT, (float)imgW, (float)imgH);
                        TrySetProp(pic, "Name", batchTag + "_Img_" + pageSeq);
                        TrySetProp(pic, "Placement", XlMove);
                    } finally {
                        Release(pic, false);
                    }
                }

                // 逐条画红色实心箭头（起点=底图落点，终点=左右 SK编号 单元格边缘，严格从图指向单元格）
                foreach (var co in plan.Callouts) {
                    if (!co.HasArrow || co.Point == null) continue;
                    double px = Math.Max(0.0, Math.Min(1.0, co.Point.X));
                    double py = Math.Max(0.0, Math.Min(1.0, co.Point.Y));
                    double startX = imgL + px * imgW;
                    double startY = imgT + py * imgH;

                    string anchorCell = (co.Side == "left" ? "C" : "J") + co.ExcelRow;
                    double cL, cT, cW, cH;
                    ReadRangeRect(cadWs, anchorCell, out cL, out cT, out cW, out cH);
                    double endX = co.Side == "left" ? (cL + cW) : cL;
                    double endY = cT + cH * 0.5;

                    arrowSeq++;
                    AddRedArrowShape(shapes, batchTag + "_Arr_" + arrowSeq, startX, startY, endX, endY);
                    writtenArrows++;
                }
            } finally {
                Release(shapes, false);
            }
        }

        static void WriteHeaderBlock(object ws, int r0, int r1, int r2, string projCode, string station, string lineCode, string pageName) {
            // 清理已有合并并写入表头值
            TryUnMerge(ws, "A" + r0 + ":L" + r2);
            SetCellText(ws, "A" + r0, "名称/描述");
            SetCellText(ws, "B" + r0, "IO点位");
            SetCellText(ws, "C" + r0, "SK编号");
            SetCellText(ws, "D" + r0, "插图区域");
            SetCellText(ws, "J" + r0, "SK编号");
            SetCellText(ws, "K" + r0, "IO点位");
            SetCellText(ws, "L" + r0, "名称/描述");

            SetCellText(ws, "D" + r1, "项目编号");
            SetCellText(ws, "E" + r1, projCode);
            SetCellText(ws, "G" + r1, "工位号");
            SetCellText(ws, "H" + r1, station);

            SetCellText(ws, "D" + r2, "线体号");
            SetCellText(ws, "E" + r2, lineCode);
            SetCellText(ws, "G" + r2, "名称");
            SetCellText(ws, "H" + r2, pageName);

            string[] mergeRefs = {
                "A" + r0 + ":A" + r2, "B" + r0 + ":B" + r2, "C" + r0 + ":C" + r2,
                "D" + r0 + ":I" + r0,
                "E" + r1 + ":F" + r1, "H" + r1 + ":I" + r1,
                "E" + r2 + ":F" + r2, "H" + r2 + ":I" + r2,
                "J" + r0 + ":J" + r2, "K" + r0 + ":K" + r2, "L" + r0 + ":L" + r2
            };
            foreach (var m in mergeRefs) MergeRange(ws, m);

            // 左右列头：白底粗体、14pt、细边框
            StyleHeaderSide(ws, "A" + r0 + ":B" + r2, XlCenter);
            StyleHeaderSide(ws, "C" + r0 + ":C" + r2, XlRight);
            StyleHeaderSide(ws, "J" + r0 + ":J" + r2, XlLeft);
            StyleHeaderSide(ws, "K" + r0 + ":K" + r2, XlCenter);
            StyleHeaderSide(ws, "L" + r0 + ":L" + r2, XlLeft);

            // 中央 D..I 亮黄底 + 内部细线 + 外围中粗黑框
            object yel = null, fnt = null, interior = null;
            try {
                yel = GetIndexed(ws, "Range", "D" + r0 + ":I" + r2);
                fnt = GetProp(yel, "Font");
                TrySetProp(fnt, "Name", "宋体");
                TrySetProp(fnt, "Size", 14);
                TrySetProp(fnt, "Bold", true);
                TrySetProp(fnt, "Color", ColorBlack);
                interior = GetProp(yel, "Interior");
                TrySetProp(interior, "Color", ColorYellow);
                TrySetProp(yel, "HorizontalAlignment", XlCenter);
                TrySetProp(yel, "VerticalAlignment", XlCenter);
                SetAllThinBorders(yel);
                SetOuterMediumBorders(yel);
            } finally {
                Release(interior, false);
                Release(fnt, false);
                Release(yel, false);
            }
        }

        static void StyleHeaderSide(object ws, string addr, int hAlign) {
            object rng = null, fnt = null, interior = null;
            try {
                rng = GetIndexed(ws, "Range", addr);
                fnt = GetProp(rng, "Font");
                TrySetProp(fnt, "Name", "宋体");
                TrySetProp(fnt, "Size", 14);
                TrySetProp(fnt, "Bold", true);
                TrySetProp(fnt, "Color", ColorBlack);
                interior = GetProp(rng, "Interior");
                TrySetProp(interior, "Color", ColorWhite);
                TrySetProp(rng, "HorizontalAlignment", hAlign);
                TrySetProp(rng, "VerticalAlignment", XlCenter);
                SetAllThinBorders(rng);
            } finally {
                Release(interior, false);
                Release(fnt, false);
                Release(rng, false);
            }
        }

        static void StyleCanvasFrame(object ws, int dStart, int dEnd) {
            object rng = null, interior = null;
            try {
                rng = GetIndexed(ws, "Range", "D" + dStart + ":I" + dEnd);
                interior = GetProp(rng, "Interior");
                TrySetProp(interior, "Color", ColorWhite);
                SetBorder(rng, XlInsideVertical, XlLineStyleNone, XlThin);
                SetBorder(rng, XlInsideHorizontal, XlLineStyleNone, XlThin);
                SetOuterMediumBorders(rng);
            } finally {
                Release(interior, false);
                Release(rng, false);
            }
        }

        static void StyleCalloutColumns(object ws, int dStart, int dEnd) {
            StyleDataColumn(ws, "A" + dStart + ":A" + dEnd, XlRight, true, true);
            StyleDataColumn(ws, "B" + dStart + ":B" + dEnd, XlCenter, true, true);
            StyleDataColumn(ws, "C" + dStart + ":C" + dEnd, XlRight, true, false);
            StyleDataColumn(ws, "J" + dStart + ":J" + dEnd, XlLeft, false, true);
            StyleDataColumn(ws, "K" + dStart + ":K" + dEnd, XlCenter, true, true);
            StyleDataColumn(ws, "L" + dStart + ":L" + dEnd, XlLeft, true, true);
        }

        static void StyleDataColumn(object ws, string addr, int hAlign, bool leftBorder, bool rightBorder) {
            object rng = null, interior = null;
            try {
                rng = GetIndexed(ws, "Range", addr);
                interior = GetProp(rng, "Interior");
                TrySetProp(interior, "Color", ColorWhite);
                TrySetProp(rng, "HorizontalAlignment", hAlign);
                TrySetProp(rng, "VerticalAlignment", XlCenter);
                TrySetProp(rng, "WrapText", false);
                SetBorder(rng, XlEdgeTop, XlContinuous, XlThin);
                SetBorder(rng, XlEdgeBottom, XlContinuous, XlThin);
                SetBorder(rng, XlInsideHorizontal, XlContinuous, XlThin);
                SetBorder(rng, XlEdgeLeft, leftBorder ? XlContinuous : XlLineStyleNone, XlThin);
                SetBorder(rng, XlEdgeRight, rightBorder ? XlContinuous : XlLineStyleNone, XlThin);
            } finally {
                Release(interior, false);
                Release(rng, false);
            }
        }

        static void WriteCalloutRow(object ws, LineupCadCallout co, LineupBomSheetRef bomRef) {
            int r = co.ExcelRow;
            string numCol = co.Side == "left" ? "C" : "J";
            string ioCol = co.Side == "left" ? "B" : "K";
            string descCol = co.Side == "left" ? "A" : "L";
            string numCellRef = numCol + r;
            string ioCellRef = ioCol + r;
            string descCellRef = descCol + r;

            bool isNumFormula;
            string numExpr = LineupWorkflowOps.BuildCadNumberFormula(bomRef, co.Number, out isNumFormula);
            if (isNumFormula) SetCellFormula(ws, numCellRef, numExpr);
            else SetCellText(ws, numCellRef, numExpr);

            // 未定位箭头项用淡黄底提醒，与插件预览及标准导出保持一致
            if (!co.HasArrow) {
                object cell = null, interior = null;
                try {
                    cell = GetIndexed(ws, "Range", numCellRef);
                    interior = GetProp(cell, "Interior");
                    TrySetProp(interior, "Color", ColorWarnFill);
                } finally {
                    Release(interior, false);
                    Release(cell, false);
                }
            }

            string tagSuf = LineupWorkflowOps.FormatTagSuffix(co.Tag);
            // 仅当该 SK 编号确实在原表 BOM 中找到（isNumFormula == true）时才写 VLOOKUP 联动公式；
            // 否则直接写静态描述与 IO 点位，避免原表 BOM 缺该编号时 IFERROR(VLOOKUP) 求值为空导致描述和点位空白。
            string descFormula = isNumFormula && bomRef != null && bomRef.DescCol1 > 0
                ? LineupWorkflowOps.BuildCadVlookupFormula(bomRef, numCellRef, bomRef.DescCol1, tagSuf)
                : "";
            string ioFormula = isNumFormula && bomRef != null && bomRef.AddrCol1 > 0
                ? LineupWorkflowOps.BuildCadVlookupFormula(bomRef, numCellRef, bomRef.AddrCol1, "")
                : "";

            if (descFormula.Length > 0) SetCellFormula(ws, descCellRef, descFormula);
            else SetCellText(ws, descCellRef, (co.Description ?? "") + tagSuf);

            if (ioFormula.Length > 0) SetCellFormula(ws, ioCellRef, ioFormula);
            else SetCellText(ws, ioCellRef, co.Address ?? "");
        }

        static void AddRedArrowShape(object shapes, string name, double startX, double startY, double endX, double endY) {
            // 防止完全重合导致退化线
            if (Math.Abs(endX - startX) < 1.0 && Math.Abs(endY - startY) < 1.0) endX += 4.0;
            object shp = null, line = null, foreColor = null;
            try {
                try {
                    shp = Call(shapes, "AddConnector", MsoConnectorStraight, (float)startX, (float)startY, (float)endX, (float)endY);
                } catch {
                    shp = Call(shapes, "AddLine", (float)startX, (float)startY, (float)endX, (float)endY);
                }
                TrySetProp(shp, "Name", name);
                TrySetProp(shp, "Placement", XlMoveAndSize);
                line = GetProp(shp, "Line");
                foreColor = GetProp(line, "ForeColor");
                TrySetProp(foreColor, "RGB", ColorRed);
                TrySetProp(line, "Weight", 2.5f);
                TrySetProp(line, "BeginArrowheadStyle", MsoArrowheadNone);
                TrySetProp(line, "EndArrowheadStyle", MsoArrowheadTriangle);
                TrySetProp(line, "EndArrowheadWidth", MsoArrowheadWidthMedium);
                TrySetProp(line, "EndArrowheadLength", MsoArrowheadLengthMedium);
            } finally {
                Release(foreColor, false);
                Release(line, false);
                Release(shp, false);
            }
        }

        // ==================== 底层 COM 工具 ====================
        static void ClearBlankCadArea(object ws, int clearEndRow) {
            object rng = null;
            try {
                rng = GetIndexed(ws, "Range", "A1:L" + Math.Max(45, clearEndRow));
                try { Call(rng, "UnMerge"); } catch { }
                try { Call(rng, "Clear"); } catch { }
            } finally {
                Release(rng, false);
            }
        }

        static void ApplyStandardCadColumnWidths(object ws) {
            for (int c = 0; c < LineupCadLayout.ColWidths.Length; c++) {
                object col = null;
                try {
                    string colName = LineupWorkflowOps.ColLetters(c + 1);
                    col = GetIndexed(ws, "Columns", colName + ":" + colName);
                    TrySetProp(col, "ColumnWidth", LineupCadLayout.ColWidths[c]);
                } finally {
                    Release(col, false);
                }
            }
        }

        static void SetRangeRowHeight(object ws, int rStart, int rEnd, double pt) {
            object rng = null;
            try {
                rng = GetIndexed(ws, "Rows", rStart + ":" + rEnd);
                TrySetProp(rng, "RowHeight", pt);
            } finally {
                Release(rng, false);
            }
        }

        static void StyleBasePageFont(object ws, int rStart, int rEnd) {
            object rng = null, fnt = null;
            try {
                rng = GetIndexed(ws, "Range", "A" + rStart + ":L" + rEnd);
                fnt = GetProp(rng, "Font");
                TrySetProp(fnt, "Name", "宋体");
                TrySetProp(fnt, "Size", 14);
                TrySetProp(fnt, "Bold", false);
                TrySetProp(fnt, "Color", ColorBlack);
            } finally {
                Release(fnt, false);
                Release(rng, false);
            }
        }

        static void SetCellText(object ws, string cellRef, string text) {
            object cell = null;
            try {
                cell = GetIndexed(ws, "Range", cellRef);
                if (!string.IsNullOrEmpty(text)) TrySetProp(cell, "NumberFormat", "@");
                SetProp(cell, "Value2", text ?? "");
            } finally {
                Release(cell, false);
            }
        }

        static void SetCellFormula(object ws, string cellRef, string formula) {
            object cell = null;
            try {
                cell = GetIndexed(ws, "Range", cellRef);
                // 写公式前恢复常规格式，避免目标格原先是文本格式 "@" 导致显示公式源码不计算
                TrySetProp(cell, "NumberFormat", "General");
                SetProp(cell, "Formula", formula);
            } finally {
                Release(cell, false);
            }
        }

        static void TryUnMerge(object ws, string addr) {
            object rng = null;
            try {
                rng = GetIndexed(ws, "Range", addr);
                Call(rng, "UnMerge");
            } catch {
            } finally {
                Release(rng, false);
            }
        }

        static void MergeRange(object ws, string addr) {
            object rng = null;
            try {
                rng = GetIndexed(ws, "Range", addr);
                Call(rng, "Merge");
            } catch {
            } finally {
                Release(rng, false);
            }
        }

        static void SetAllThinBorders(object rng) {
            SetBorder(rng, XlEdgeLeft, XlContinuous, XlThin);
            SetBorder(rng, XlEdgeTop, XlContinuous, XlThin);
            SetBorder(rng, XlEdgeBottom, XlContinuous, XlThin);
            SetBorder(rng, XlEdgeRight, XlContinuous, XlThin);
            SetBorder(rng, XlInsideVertical, XlContinuous, XlThin);
            SetBorder(rng, XlInsideHorizontal, XlContinuous, XlThin);
        }

        static void SetOuterMediumBorders(object rng) {
            SetBorder(rng, XlEdgeLeft, XlContinuous, XlMedium);
            SetBorder(rng, XlEdgeTop, XlContinuous, XlMedium);
            SetBorder(rng, XlEdgeBottom, XlContinuous, XlMedium);
            SetBorder(rng, XlEdgeRight, XlContinuous, XlMedium);
        }

        static void SetBorder(object rng, int edge, int lineStyle, int weight) {
            object borders = null, b = null;
            try {
                borders = GetProp(rng, "Borders");
                b = GetIndexed(borders, "Item", edge);
                TrySetProp(b, "LineStyle", lineStyle);
                if (lineStyle != XlLineStyleNone) {
                    TrySetProp(b, "Weight", weight);
                    TrySetProp(b, "Color", ColorBlack);
                }
            } catch {
            } finally {
                Release(b, false);
                Release(borders, false);
            }
        }

        static void ReadRangeRect(object ws, string addr, out double left, out double top, out double width, out double height) {
            object rng = null;
            try {
                rng = GetIndexed(ws, "Range", addr);
                left = Convert.ToDouble(GetProp(rng, "Left"), CultureInfo.InvariantCulture);
                top = Convert.ToDouble(GetProp(rng, "Top"), CultureInfo.InvariantCulture);
                width = Convert.ToDouble(GetProp(rng, "Width"), CultureInfo.InvariantCulture);
                height = Convert.ToDouble(GetProp(rng, "Height"), CultureInfo.InvariantCulture);
            } finally {
                Release(rng, false);
            }
        }

        static void TryAddHorizontalPageBreak(object ws, int row) {
            object breaks = null, cell = null;
            try {
                breaks = GetProp(ws, "HPageBreaks");
                cell = GetIndexed(ws, "Range", "A" + row);
                Call(breaks, "Add", cell);
            } catch {
            } finally {
                Release(cell, false);
                Release(breaks, false);
            }
        }

        static void TryRemoveHorizontalPageBreaksInRange(object ws, int startRow, int endRow) {
            object breaks = null;
            try {
                breaks = GetProp(ws, "HPageBreaks");
                int cnt = SafeCount(breaks);
                for (int i = cnt; i >= 1; i--) {
                    object brk = null, loc = null;
                    try {
                        brk = GetIndexed(breaks, "Item", i);
                        loc = GetProp(brk, "Location");
                        if (loc != null) {
                            int r = Convert.ToInt32(GetProp(loc, "Row"));
                            if (r >= startRow && r <= endRow) Call(brk, "Delete");
                        }
                    } catch {
                    } finally {
                        Release(loc, false);
                        Release(brk, false);
                    }
                }
            } catch {
            } finally {
                Release(breaks, false);
            }
        }

        static void TryHideGridlinesOnSheet(object app, object cadWs) {
            object win = null;
            try {
                Call(cadWs, "Activate");
                win = GetProp(app, "ActiveWindow");
                if (win != null) TrySetProp(win, "DisplayGridlines", false);
            } catch {
            } finally {
                Release(win, false);
            }
        }

        static string BuildBackupPath(string fullPath) {
            string dir = Path.GetDirectoryName(fullPath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(fullPath) ?? "Lineup";
            string ext = Path.GetExtension(fullPath);
            if (string.IsNullOrEmpty(ext)) ext = ".xlsx";
            return Path.Combine(dir, stem + ".bak" + ext);
        }

        static List<string> ReadSheetNames(object sheets, int sheetCount) {
            var names = new List<string>(sheetCount);
            for (int i = 1; i <= sheetCount; i++) {
                object sh = null;
                try {
                    sh = GetIndexed(sheets, "Item", i);
                    names.Add(Convert.ToString(GetProp(sh, "Name")) ?? "");
                } finally {
                    Release(sh, false);
                }
            }
            return names;
        }

        static object FindAlreadyOpenWorkbook(object workbooks, int count, string targetFullPath) {
            string normTarget = NormalizeFilePath(targetFullPath);
            for (int i = 1; i <= count; i++) {
                object candidate = null;
                try {
                    candidate = GetIndexedWithRetry(workbooks, "Item", i);
                    string fn = Convert.ToString(GetPropWithRetry(candidate, "FullName")) ?? "";
                    if (!string.IsNullOrWhiteSpace(fn)) {
                        string norm = NormalizeFilePath(fn);
                        if (string.Equals(norm, normTarget, StringComparison.OrdinalIgnoreCase)) {
                            object matched = candidate;
                            candidate = null;
                            return matched;
                        }
                    }
                } catch {
                } finally {
                    Release(candidate, false);
                }
            }
            return null;
        }

        static object OpenReadWriteWithRetry(object workbooks, string fullPath) {
            for (int attempt = 0; attempt < 3; attempt++) {
                try {
                    try {
                        // ReadOnly = false，IgnoreReadOnlyRecommended = true
                        return Call(workbooks, "Open", fullPath, 0, false, Type.Missing, "", "", true);
                    } catch (TargetInvocationException tie) {
                        var inner = tie.InnerException;
                        if (inner is ArgumentException || inner is MissingMemberException) {
                            return Call(workbooks, "Open", fullPath, 0, false);
                        }
                        throw;
                    } catch (ArgumentException) {
                        return Call(workbooks, "Open", fullPath, 0, false);
                    }
                } catch (Exception ex) {
                    var comEx = UnwrapComException(ex);
                    if (comEx != null && (comEx.ErrorCode == RpcECallRejected || comEx.ErrorCode == RpcEServerCallRetryLater) && attempt < 2) {
                        Thread.Sleep(200);
                        continue;
                    }
                    throw;
                }
            }
            throw new InvalidOperationException("表格组件持续繁忙，无法打开工作簿。");
        }

        static void SaveWorkbookWithRetry(object wb) {
            for (int attempt = 0; attempt < 3; attempt++) {
                try {
                    Call(wb, "Save");
                    return;
                } catch (Exception ex) {
                    var comEx = UnwrapComException(ex);
                    if (comEx != null && (comEx.ErrorCode == RpcECallRejected || comEx.ErrorCode == RpcEServerCallRetryLater) && attempt < 2) {
                        Thread.Sleep(200);
                        continue;
                    }
                    throw;
                }
            }
        }

        static bool CloseWorkbookWithRetry(object wb, bool saveChanges) {
            for (int attempt = 0; attempt < 3; attempt++) {
                try {
                    Call(wb, "Close", saveChanges);
                    return true;
                } catch (Exception ex) {
                    var comEx = UnwrapComException(ex);
                    if (comEx != null && (comEx.ErrorCode == RpcECallRejected || comEx.ErrorCode == RpcEServerCallRetryLater) && attempt < 2) {
                        Thread.Sleep(150);
                        continue;
                    }
                    return false;
                }
            }
            return false;
        }

        static void FillGridFromRangeValue(
            object rawVal,
            int firstRow,
            int firstCol,
            SortedDictionary<int, Dictionary<int, string>> grid) {
            if (rawVal == null || rawVal is DBNull) return;
            var arr = rawVal as object[,];
            if (arr != null) {
                int rLow = arr.GetLowerBound(0), rHigh = arr.GetUpperBound(0);
                int cLow = arr.GetLowerBound(1), cHigh = arr.GetUpperBound(1);
                for (int r = rLow; r <= rHigh; r++) {
                    Dictionary<int, string> rowMap = null;
                    int excelRow = firstRow + (r - rLow);
                    for (int c = cLow; c <= cHigh; c++) {
                        string text = FormatComValue(arr[r, c]);
                        if (string.IsNullOrEmpty(text)) continue;
                        if (rowMap == null) {
                            if (!grid.TryGetValue(excelRow, out rowMap)) {
                                rowMap = new Dictionary<int, string>();
                                grid[excelRow] = rowMap;
                            }
                        }
                        int excelCol0 = (firstCol - 1) + (c - cLow);
                        rowMap[excelCol0] = text;
                    }
                }
                return;
            }
            string single = FormatComValue(rawVal);
            if (!string.IsNullOrEmpty(single)) {
                grid[firstRow] = new Dictionary<int, string> { { firstCol - 1, single } };
            }
        }

        static string FormatComValue(object val) {
            if (val == null || val is DBNull) return "";
            var s = val as string;
            if (s != null) return s;
            if (val is double) {
                double d = (double)val;
                if (double.IsNaN(d) || double.IsInfinity(d)) return "";
                if (Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15) return Math.Round(d).ToString("0", CultureInfo.InvariantCulture);
                return d.ToString("G15", CultureInfo.InvariantCulture);
            }
            if (val is int) {
                int iv = (int)val;
                if ((iv & unchecked((int)0xFFFF0000)) == unchecked((int)0x800A0000)) return "";
                return iv.ToString(CultureInfo.InvariantCulture);
            }
            if (val is DateTime) {
                var dt = (DateTime)val;
                return dt.TimeOfDay == TimeSpan.Zero
                    ? dt.ToString("yyyy/M/d", CultureInfo.InvariantCulture)
                    : dt.ToString("yyyy/M/d HH:mm:ss", CultureInfo.InvariantCulture);
            }
            if (val is bool) return ((bool)val) ? "TRUE" : "FALSE";
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
        }

        static HashSet<int> SnapshotSpreadsheetProcessIds() {
            var ids = new HashSet<int>();
            foreach (string name in new[] { "EXCEL", "et", "wps" }) {
                foreach (int id in SnapshotProcessIds(name)) ids.Add(id);
            }
            return ids;
        }

        static HashSet<int> SnapshotProcessIds(string processName) {
            var ids = new HashSet<int>();
            if (string.IsNullOrEmpty(processName)) return ids;
            Process[] procs = null;
            try {
                procs = Process.GetProcessesByName(processName);
                foreach (var p in procs) { try { ids.Add(p.Id); } catch { } }
            } catch {
            } finally {
                if (procs != null) foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
            return ids;
        }

        static int TryGetAppProcessId(object app) {
            if (app == null) return 0;
            try {
                object hw = GetProp(app, "Hwnd");
                if (hw == null) return 0;
                IntPtr hwnd = new IntPtr(Convert.ToInt64(hw));
                if (hwnd == IntPtr.Zero) return 0;
                int pid;
                GetWindowThreadProcessId(hwnd, out pid);
                return pid > 0 ? pid : 0;
            } catch {
                return 0;
            }
        }

        static void SafeKillProcess(int pid) {
            if (pid <= 0) return;
            try {
                using (var proc = Process.GetProcessById(pid)) { if (!proc.HasExited) proc.Kill(); }
            } catch { }
        }

        static int SafeCount(object collection) {
            if (collection == null) return 0;
            try { return Convert.ToInt32(GetPropWithRetry(collection, "Count")); } catch { return 0; }
        }

        static object GetPropWithRetry(object target, string name) {
            for (int attempt = 0; attempt < 3; attempt++) {
                try {
                    return GetProp(target, name);
                } catch (Exception ex) {
                    var comEx = UnwrapComException(ex);
                    if (comEx != null && (comEx.ErrorCode == RpcECallRejected || comEx.ErrorCode == RpcEServerCallRetryLater) && attempt < 2) {
                        Thread.Sleep(150);
                        continue;
                    }
                    throw;
                }
            }
            return GetProp(target, name);
        }

        static object GetIndexedWithRetry(object target, string name, params object[] args) {
            for (int attempt = 0; attempt < 3; attempt++) {
                try {
                    return GetIndexed(target, name, args);
                } catch (Exception ex) {
                    var comEx = UnwrapComException(ex);
                    if (comEx != null && (comEx.ErrorCode == RpcECallRejected || comEx.ErrorCode == RpcEServerCallRetryLater) && attempt < 2) {
                        Thread.Sleep(150);
                        continue;
                    }
                    throw;
                }
            }
            return GetIndexed(target, name, args);
        }

        static object GetProp(object target, string name) {
            return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);
        }

        static object GetIndexed(object target, string name, params object[] args) {
            return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args);
        }

        static void SetProp(object target, string name, object value) {
            target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value });
        }

        static void TrySetProp(object target, string name, object value) {
            try { SetProp(target, name, value); } catch { }
        }

        static object Call(object target, string name, params object[] args) {
            return target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args);
        }

        static COMException UnwrapComException(Exception ex) {
            while (ex != null) {
                var c = ex as COMException;
                if (c != null) return c;
                ex = ex.InnerException;
            }
            return null;
        }

        static string CleanError(Exception ex) {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            if (ex == null) return "未知错误";
            string msg = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (msg.Length > 140) msg = msg.Substring(0, 140) + "…";
            return msg;
        }

        static void Release(object comObj, bool finalRelease) {
            if (comObj == null) return;
            try {
                if (Marshal.IsComObject(comObj)) {
                    if (finalRelease) Marshal.FinalReleaseComObject(comObj);
                    else Marshal.ReleaseComObject(comObj);
                }
            } catch { }
        }

        static void ReleaseComGarbage() {
            try {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            } catch { }
        }
    }
}
