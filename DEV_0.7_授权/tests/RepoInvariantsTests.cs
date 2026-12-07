using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TianGongCadSuite;
using TianGongCadSuite.Licensing;

namespace PanelTests {
    // 仓库级结构与契约不变量测试（把原分散在 HANDOVER.md / PROJECT.md / AUTO-HOLE.md / LICENSE.md 中的硬约束变成可执行断言）。
    internal static class RepoInvariantsTests {
        static readonly int[] RetiredCommandIds = new int[] { 1, 4, 10, 12 };

        internal static void Run(Action<string, bool> check) {
            CheckModuleCatalog(check);
            CheckAdminIsolation(check);
            CheckVersionConsistency(check);
            CheckLicenseSlots(check);
            CheckHoleStandardTableParity(check);
            CheckGeometryUnitRobustness(check);
        }

        static void CheckModuleCatalog(Action<string, bool> check) {
            using (var registry = ModuleCatalog.Create(new ToolContext(null))) {
                var retired = new HashSet<int>(RetiredCommandIds);
                var seen = new HashSet<int>();
                bool allPositive = true;
                bool allUnique = true;
                bool noneRetiredExposed = true;
                bool allTitled = true;

                foreach (var cmd in registry.Commands) {
                    if (cmd.Id <= 0) allPositive = false;
                    if (!seen.Add(cmd.Id)) allUnique = false;
                    if (retired.Contains(cmd.Id)) noneRetiredExposed = false;
                    if (string.IsNullOrWhiteSpace(cmd.Title) || string.IsNullOrWhiteSpace(cmd.Description)) allTitled = false;
                }

                check("ModuleCatalog: 至少注册一个功能区命令", registry.Commands.Count > 0);
                check("ModuleCatalog: 所有命令 ID 为正数", allPositive);
                check("ModuleCatalog: 所有命令 ID 全局唯一", allUnique);
                check("ModuleCatalog: 已下线命令 ID {1,4,10,12} 未重新暴露", noneRetiredExposed);
                check("ModuleCatalog: 所有命令均含非空标题与描述", allTitled);
            }

            // ToolRegistry.Add 必须拒绝重复模块 ID 与重复命令 ID
            bool rejectedDupCmd = false;
            using (var reg = new ToolRegistry()) {
                reg.Add(new StubModule("m1", 901));
                try { reg.Add(new StubModule("m2", 901)); }
                catch (ArgumentException) { rejectedDupCmd = true; }
            }
            check("ToolRegistry: 拒绝跨模块重复命令 ID", rejectedDupCmd);

            bool rejectedDupMod = false;
            using (var reg = new ToolRegistry()) {
                reg.Add(new StubModule("dup", 901));
                try { reg.Add(new StubModule("dup", 902)); }
                catch (ArgumentException) { rejectedDupMod = true; }
            }
            check("ToolRegistry: 拒绝重复模块 ID", rejectedDupMod);
        }

        static void CheckAdminIsolation(Action<string, bool> check) {
            Assembly pluginAsm = typeof(PanelAddIn).Assembly;
            bool leakedAdmin = false;
            foreach (Type t in pluginAsm.GetTypes()) {
                if (t.Name.IndexOf("LicenseAdmin", StringComparison.OrdinalIgnoreCase) >= 0
                    || t.Name.IndexOf("LicenseLedger", StringComparison.OrdinalIgnoreCase) >= 0) {
                    leakedAdmin = true;
                    break;
                }
            }
            check("构建隔离: src/Admin 类型绝不编入 TianGongCadSuite.dll", !leakedAdmin);
        }

        static void CheckVersionConsistency(Action<string, bool> check) {
            Version v = typeof(PanelAddIn).Assembly.GetName().Version;
            check("版本一致性: AssemblyVersion 与 LicenseConstants.Major/Minor 一致",
                v != null && v.Major == LicenseConstants.Major && v.Minor == LicenseConstants.Minor);

            string dir = Path.GetDirectoryName(typeof(RepoInvariantsTests).Assembly.Location);
            string versionFile = FindUp(dir, "VERSION");
            if (versionFile != null) {
                string raw = File.ReadAllText(versionFile).Trim();
                string[] parts = raw.Split('.');
                int maj, min, pat;
                bool ok = parts.Length >= 3
                    && int.TryParse(parts[0], out maj)
                    && int.TryParse(parts[1], out min)
                    && int.TryParse(parts[2], out pat)
                    && v.Major == maj && v.Minor == min && v.Build == pat;
                check("版本一致性: AssemblyVersion 与 VERSION 文件一致 (" + raw + ")", ok);
            }
        }

        static void CheckLicenseSlots(Action<string, bool> check) {
            bool validKeyId = !string.IsNullOrWhiteSpace(LicenseKeySlot.KeyId)
                && !string.Equals(LicenseKeySlot.KeyId, "placeholder", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(LicenseKeySlot.KeyId, "testmaster", StringComparison.OrdinalIgnoreCase);
            check("授权槽: LicenseKeySlot.KeyId 非占位且非 testmaster", validKeyId);

            bool validServerUrl = !string.IsNullOrWhiteSpace(LicenseServerSlot.Url)
                && LicenseServerSlot.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            check("授权槽: LicenseServerSlot.Url 为有效 HTTPS 地址", validServerUrl);
        }

        static void CheckHoleStandardTableParity(Action<string, bool> check) {
            bool allTapStd = true;
            bool allCbStd = true;
            bool allClrStd = true;
            foreach (var row in HoleMatcher.Table) {
                var tap = HoleMatcher.FromRow(row, HoleKind.Tapped);
                if (HoleStandards.Resolve(tap) == null) allTapStd = false;

                var cb = HoleMatcher.FromRow(row, HoleKind.Counterbore);
                if (HoleStandards.Resolve(cb) == null) allCbStd = false;

                var clrMid = HoleMatcher.FromRow(row, HoleKind.Through);
                if (HoleStandards.Resolve(clrMid) == null) allClrStd = false;

                var clrClose = new HoleSpec { Kind = HoleKind.Through, ThreadSize = row.Size, HoleDiameter = row.ClearanceClose };
                if (HoleStandards.Resolve(clrClose) == null) allClrStd = false;
            }
            check("AutoHole 规格表一致性: HoleMatcher.Table 全部规格的螺纹孔均命中 GB Metric 标准表", allTapStd);
            check("AutoHole 规格表一致性: HoleMatcher.Table 全部规格的沉孔均命中 GB Metric 标准表", allCbStd);
            check("AutoHole 规格表一致性: HoleMatcher.Table 全部规格的过孔（紧密/普通）均命中 GB Metric 标准表", allClrStd);
        }

        static void CheckGeometryUnitRobustness(Action<string, bool> check) {
            V3 huge = new V3(1e200, 0, 0).Unit();
            check("Geometry V3.Unit: 大量级有限向量不因平方溢出归零", huge.Finite && Math.Abs(huge.X - 1.0) < 1e-12 && Math.Abs(huge.Length - 1.0) < 1e-12);
            bool rejZero = false, rejNan = false, rejInf = false;
            try { new V3(0, 0, 0).Unit(); } catch (ArgumentException) { rejZero = true; }
            try { new V3(double.NaN, 1, 0).Unit(); } catch (ArgumentException) { rejNan = true; }
            try { new V3(double.PositiveInfinity, 0, 0).Unit(); } catch (ArgumentException) { rejInf = true; }
            check("Geometry V3.Unit: 零向量/NaN/Infinity 显式拒绝", rejZero && rejNan && rejInf);
        }

        static string FindUp(string startDir, string fileName) {
            string cur = startDir;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(cur); i++) {
                string candidate = Path.Combine(cur, fileName);
                if (File.Exists(candidate)) return candidate;
                string hostCandidate = Path.Combine(cur, "DEV_0.7_授权", fileName);
                if (File.Exists(hostCandidate)) return hostCandidate;
                cur = Path.GetDirectoryName(cur);
            }
            return null;
        }

        sealed class StubModule : IToolModule {
            readonly string id;
            readonly int cmdId;
            public StubModule(string id, int cmdId) { this.id = id; this.cmdId = cmdId; }
            public string Id { get { return id; } }
            public IEnumerable<ToolCommand> Commands { get { yield return new ToolCommand(cmdId, "T", "D", "H", () => true, () => { }); } }
            public void Dispose() { }
        }
    }
}
