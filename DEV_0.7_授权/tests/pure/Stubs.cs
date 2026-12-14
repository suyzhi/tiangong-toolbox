using System.Collections.Generic;

namespace TianGongCadSuite {
    // 真正的 ConverterHost 在 src/Modules/FormatConvert/FormatConvertModule.cs（依赖 WinForms，这里不编译）。
    // 只为让 FormatConvertTests.cs 能编译；用到它的断言不在 tests/pure 里运行（见 Program.cs）。
    public static class ConverterHost {
        public const string ExeName = "TianGongConverter.exe";
        public static string Resolve(){ return null; }
    }

    // 真正的 LineupExcelComReader / LineupExcelComWriter 依赖 Windows COM/注册表；
    // 纯逻辑测试入口（tests/pure/Program.cs）不调用 COM 实机方法，仅做编译占位。
    internal static class LineupExcelComReader {
        internal static bool LastReadWasAlreadyOpenForTest = false;
        internal static string LastReadEngineNameForTest = "";
        public static LineupImport TryReadOpenWorkbookIfDirty(string path, bool allowDuplicates) {
            LastReadWasAlreadyOpenForTest = false;
            LastReadEngineNameForTest = "";
            return null;
        }
        public static LineupImport Read(string path, bool allowDuplicates, bool isTsd) {
            throw new System.InvalidOperationException("tests/pure 环境不支持 Excel/WPS COM 兜底读取。");
        }
        internal static LineupImport ReadWithProgId(string path, string progId, bool allowDuplicates, bool isTsd) {
            throw new System.InvalidOperationException("tests/pure 环境不支持 Excel/WPS COM 兜底读取。");
        }
    }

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

    internal static class LineupExcelComWriter {
        internal static string ForceProgIdForTest = null;
        public static LineupEmbedResult EmbedCadPages(LineupEmbedRequest request) {
            throw new System.InvalidOperationException("tests/pure 环境不支持 Excel/WPS COM 嵌入写入。");
        }
        public static LineupRollbackResult RollbackBatch(LineupEmbedBatch batch) {
            throw new System.InvalidOperationException("tests/pure 环境不支持 Excel/WPS COM 撤回。");
        }
        internal static bool IsExistingCalloutNumber(string raw) {
            return LineupWorkflowOps.IsExistingCalloutNumber(raw);
        }
    }
}
