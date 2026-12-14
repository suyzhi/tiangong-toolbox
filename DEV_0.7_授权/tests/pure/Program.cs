using System;

// 纯逻辑测试入口（不需要天工 CAD）。见 PureTests.csproj。
// FormatConvertTests.Pure() 整套不在这里跑：其中"worker 解析到插件旁的 TianGongConverter.exe"
// 一项依赖 Windows 上 build.ps1 的编译产物，只能由 PanelTests.exe 验证。
static class PureProgram {
    static int Main(){
        int failed = 0;
        failed += Run("AutoHole", TianGongCadSuite.AutoHoleTests.Pure);
        failed += Run("FormatConvert.ResumeMarker", FormatConvertTests.ResumeMarker);
        failed += Run("FormatConvert.SameNameTargets", FormatConvertTests.SameNameTargets);
        failed += Run("FormatConvert.CommandLineQuoting", FormatConvertTests.CommandLineQuoting);
        failed += Run("FormatConvert.DynamicQueueAndFilter", FormatConvertTests.DynamicQueueAndFilter);
        failed += Run("FormatConvert.MultiStationOutputModes", FormatConvertTests.MultiStationOutputModes);
        failed += Run("PanelNaming", TianGongCadSuite.PanelNamingPureTests.Run);
        failed += Run("PanelPlates", TianGongCadSuite.PanelPlatesPureTests.Run);
        failed += Run("RulesPattern", TianGongCadSuite.RulesPatternPureTests.Run);
        failed += Run("PropCard", TianGongCadSuite.PropCardPureTests.Run);
        failed += Run("BatchRename", TianGongCadSuite.BatchRenamePureTests.Run);
        failed += Run("HoleCheckSpeed", TianGongCadSuite.HoleCheckSpeedPureTests.Run);
        failed += Run("DrawingPlan", TianGongCadSuite.DrawingPlanPureTests.Run);
        failed += Run("DrawingTolerance", TianGongCadSuite.DrawingTolerancePureTests.Run);
        failed += Run("DrawingWave1", TianGongCadSuite.DrawingWave1PureTests.Run);
        failed += Run("DrawingWave2", TianGongCadSuite.DrawingWave2PureTests.Run);
        failed += Run("DrawingWave3", TianGongCadSuite.DrawingWave3PureTests.Run);
        failed += Run("DrawingStandards", TianGongCadSuite.DrawingStandardsPureTests.Run);
        failed += Run("QuickBom", TianGongCadSuite.QuickBomPureTests.Run);
        failed += Run("LineupXlsx", TianGongCadSuite.LineupXlsxPureTests.Run);
        Console.WriteLine(failed == 0 ? "ALL PURE SUITES PASSED" : failed + " SUITE(S) FAILED");
        return failed == 0 ? 0 : 1;
    }
    static int Run(string name, Action suite){
        try { suite(); Console.WriteLine("== " + name + " OK"); return 0; }
        catch (Exception e) { Console.WriteLine("== " + name + " FAILED: " + e.Message); return 1; }
    }
}
