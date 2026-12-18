using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TianGongCadSuite {
    // 出图清单工作台（0.13.0，属性卡填写 + 批量改名 + 快速出清单三合一）的统一行模型与纯逻辑。
    // 不依赖 CAD / WinForms，全部在 tests/pure 与 PanelTests.exe 里覆盖。
    public sealed class WorkbenchRow {
        public readonly BomItem Bom;
        public readonly PropCardRow Prop;
        public readonly RenameRow Rename;
        public ICollection<string> PreferredPropKeys;
        public bool HasCfgFollower;
        public string CompanionProblem = "";

        public WorkbenchRow(BomItem bom, PropCardRow prop, RenameRow rename, ICollection<string> preferredPropKeys = null) {
            Bom = bom ?? new BomItem();
            Prop = prop ?? new PropCardRow();
            Rename = rename ?? new RenameRow();
            PreferredPropKeys = preferredPropKeys;
        }

        public bool IsDraftOnly {
            get { return string.Equals(Bom.ModelExt, ".dft", StringComparison.OrdinalIgnoreCase); }
        }

        public bool CanWriteProps {
            get { return !IsDraftOnly && Prop.Locked.Length == 0 && Prop.Problem.Length == 0; }
        }

        public bool RenameChanged {
            get { return Rename.Changed; }
        }

        public bool PropDirty {
            get { return CanWriteProps && Prop.Dirty; }
        }

        public bool IsMaterialEdited {
            get { return CanWriteProps && Prop.MaterialEdited; }
        }

        public bool IsCategoryEdited {
            get {
                if (!CanWriteProps) return false;
                return Prop.IsEdited("零件八大类") || Prop.IsEdited("八大类类别") || Prop.IsEdited("八大类");
            }
        }

        public string RenameProblem {
            get {
                if (Rename.Problem.Length > 0) return Rename.Problem;
                return CompanionProblem ?? "";
            }
        }

        public string DraftDisplay {
            get {
                if (IsDraftOnly) return "本文件";
                if (Bom.HasDraft) return HasCfgFollower ? "有+.cfg" : "有";
                return HasCfgFollower ? "缺 .dft (+.cfg)" : "缺 .dft";
            }
        }

        // 文件里实际对应的 Custom 属性键名（双向对称兼容别名组：零件名称/零件名、图号/零件图号、表面处理/材料处理、优先等级/加工优先等级）。
        // 优先顺序：已编辑的别名 > 天工内置属性卡（Property.xml）启用的非空别名 > 文件里其它非空别名 > 启用的已存在别名 > 其它已存在别名 > 规范字段名。
        public string PropKeyFor(string field) {
            string canonical = WorkbenchRules.CanonicalCoreField(field);
            var aliases = WorkbenchRules.OrderedAliasGroup(canonical, PreferredPropKeys);
            if (aliases.Length <= 1) return canonical;
            for (int i = 0; i < aliases.Length; i++) {
                if (Prop.IsEdited(aliases[i])) return aliases[i];
            }
            for (int i = 0; i < aliases.Length; i++) {
                string v;
                if (Prop.Original.TryGetValue(aliases[i], out v) && !string.IsNullOrWhiteSpace(v)) return aliases[i];
            }
            for (int i = 0; i < aliases.Length; i++) {
                if (Prop.Has(aliases[i])) return aliases[i];
            }
            return canonical;
        }

        public bool IsPropMissing(string field) {
            if (IsDraftOnly || Prop.Problem.Length > 0) return false;
            var aliases = WorkbenchRules.CoreAliasGroup(WorkbenchRules.CanonicalCoreField(field));
            for (int i = 0; i < aliases.Length; i++) {
                if (Prop.Has(aliases[i]) || Prop.IsEdited(aliases[i])) return false;
            }
            return true;
        }

        public bool IsPropEdited(string field) {
            if (IsDraftOnly) return false;
            var aliases = WorkbenchRules.CoreAliasGroup(WorkbenchRules.CanonicalCoreField(field));
            for (int i = 0; i < aliases.Length; i++) {
                if (Prop.IsEdited(aliases[i])) return true;
            }
            return false;
        }

        public string GetPropValue(string field) {
            string canonicalField = WorkbenchRules.CanonicalCoreField(field);
            // 锁定 / 读取失败 / 仅工程图行不能写回文件属性卡，但允许在表里修改核心 6 列供清单导出：
            // 此时直接读 Bom.*，避免改完马上弹回 Prop.Original 旧值造成屏幕显示与导出 Excel 脑裂。
            if (!CanWriteProps) {
                if (canonicalField == "零件名称") return Bom.PartName ?? "";
                if (canonicalField == "图号") return Bom.DrawingNo ?? "";
                if (canonicalField == "数量") {
                    if (!string.IsNullOrEmpty(Bom.QuantityInvalid)) return Bom.QuantityInvalid;
                    if (Bom.QuantityBlank) return "";
                    return Bom.Quantity > 0 ? Bom.Quantity.ToString() : "";
                }
                if (canonicalField == "表面处理") return Bom.SurfaceTreatment ?? "";
                if (canonicalField == "批次") return Bom.Batch ?? "";
                if (canonicalField == "优先等级") return Bom.Priority ?? "";
            }
            string key = PropKeyFor(canonicalField);
            string v = Prop.Value(key);
            bool edited = IsPropEdited(canonicalField);
            if (canonicalField == "零件名称") return v.Length > 0 || edited ? v : Bom.PartName;
            if (canonicalField == "图号") {
                if (edited) return v;
                if (v.Length > 0 && WorkbenchRules.ShouldPreferFileNameDrawingNo(Bom.ModelPath, v)) {
                    return WorkbenchRules.PreferredFileNameDrawingNo(Bom.ModelPath);
                }
                if (v.Length > 0) return v;
                return Bom.DrawingNo;
            }
            if (canonicalField == "数量") {
                if (!string.IsNullOrEmpty(Bom.QuantityInvalid)) return Bom.QuantityInvalid;
                if (Bom.QuantityBlank) return "";
                if (v.Length > 0 || edited) return v;
                return Bom.Quantity > 0 ? Bom.Quantity.ToString() : "";
            }
            if (canonicalField == "表面处理") return v.Length > 0 || edited ? v : Bom.SurfaceTreatment;
            if (canonicalField == "批次") return v.Length > 0 || edited ? v : Bom.Batch;
            if (canonicalField == "优先等级") return v.Length > 0 || edited ? v : Bom.Priority;
            return v;
        }

        // 修改任一属性格：同时记录到属性卡待写入队列 + 实时同步到清单项（并按需重算八大类）
        public void SetPropValue(string field, string value) {
            string canonicalField = WorkbenchRules.CanonicalCoreField(field);
            string clean = PropCardRow.Clean(value);
            string key = PropKeyFor(canonicalField);
            if (CanWriteProps) {
                Prop.Set(key, clean);
                // 清理同组其它别名的残留编辑键，避免同一核心列在 Edited 里分裂成多个冲突键
                var aliases = WorkbenchRules.CoreAliasGroup(canonicalField);
                for (int i = 0; i < aliases.Length; i++) {
                    if (!string.Equals(aliases[i], key, StringComparison.Ordinal)) Prop.Edited.Remove(aliases[i]);
                }
            }

            if (canonicalField == "零件名称") {
                Bom.PartName = clean;
                ReclassifyIfAuto();
            } else if (canonicalField == "图号") {
                Bom.DrawingNo = clean;
            } else if (canonicalField == "数量") {
                int q;
                if (clean.Length == 0) {
                    Bom.Quantity = 0;
                    Bom.QuantityBlank = true;
                    Bom.QuantityInvalid = "";
                } else if (int.TryParse(clean, out q) && q > 0) {
                    Bom.Quantity = q;
                    Bom.QuantityBlank = false;
                    Bom.QuantityInvalid = "";
                } else {
                    Bom.Quantity = 0;
                    Bom.QuantityBlank = false;
                    Bom.QuantityInvalid = clean;
                }
            } else if (canonicalField == "表面处理") {
                Bom.SurfaceTreatment = clean;
                ReclassifyIfAuto();
            } else if (canonicalField == "批次") {
                Bom.Batch = clean;
            } else if (canonicalField == "优先等级") {
                Bom.Priority = clean;
            } else if (canonicalField == "设计" || IsStandardCanonical(canonicalField, "作者")) {
                Bom.DesignerHint = clean;
            } else if (canonicalField == "项目名称" || IsStandardCanonical(canonicalField, "项目名")) {
                Bom.ProjectNameHint = clean;
            } else if (WorkbenchRules.IsCategoryPropField(canonicalField)) {
                int cat = BomRules.ParseCategory(clean);
                if (cat >= 1 && cat <= 8) {
                    Bom.Category = cat;
                    Bom.CategoryManual = true;
                    Bom.CategoryReason = "来自属性卡";
                } else if (clean.Length == 0) {
                    Bom.CategoryManual = false;
                    ReclassifyIfAuto();
                }
            }
        }

        public void SetCategory(int category, bool markManual) {
            if (category < 1 || category > 8) return;
            Bom.Category = category;
            Bom.CategoryManual = markManual;
            if (markManual) Bom.CategoryReason = "手动指定";
            if (CanWriteProps && markManual) {
                string catKey = ExistingCategoryPropKey();
                if (catKey.Length > 0) {
                    string origVal;
                    if (Prop.Original.TryGetValue(catKey, out origVal) && BomRules.ParseCategory(origVal) == category) {
                        Prop.Edited.Remove(catKey);
                    } else {
                        Prop.Set(catKey, BomRules.HostPropCardCategoryName(category));
                    }
                }
            }
        }

        string ExistingCategoryPropKey() {
            string[] keys = { "零件八大类", "八大类类别", "八大类" };
            for (int i = 0; i < keys.Length; i++) {
                if (Prop.IsEdited(keys[i])) return keys[i];
            }
            for (int i = 0; i < keys.Length; i++) {
                if (Prop.Original.ContainsKey(keys[i])) return keys[i];
            }
            if (PreferredPropKeys != null && PreferredPropKeys.Contains("零件八大类")) return "零件八大类";
            return "";
        }

        public void CommitPropWrites(IEnumerable<KeyValuePair<string, string>> written) {
            CommitPropWrites(written, null);
        }

        public void CommitPropWrites(IEnumerable<KeyValuePair<string, string>> written, ICollection<string> overwriteKeys) {
            if (written == null) return;
            var list = new List<KeyValuePair<string, string>>(written);
            Prop.Committed(list, overwriteKeys);
            Bom.RawCustomProps.Clear();
            foreach (var kv in Prop.Original) Bom.RawCustomProps[kv.Key] = kv.Value ?? "";
            Bom.RawStandardProps.Clear();
            foreach (var kv in Prop.StandardOriginal) Bom.RawStandardProps[kv.Key] = kv.Value ?? "";
            bool wroteCategory = false;
            for (int i = 0; i < list.Count; i++) {
                string k = list[i].Key;
                string v = list[i].Value ?? "";
                if (string.Equals(k, "数量", StringComparison.Ordinal)) {
                    int q;
                    Bom.PropQuantity = (int.TryParse(v.Trim(), out q) && q > 0) ? q : 0;
                } else if (WorkbenchRules.IsCategoryPropField(k)) {
                    wroteCategory = true;
                }
            }
            if (wroteCategory && Bom.CategoryManual) {
                Bom.CategoryReason = "来自属性卡";
            }
        }

        public void SetMaterial(string value) {
            string clean = PropCardRow.Clean(value);
            Bom.Material = clean;
            if (CanWriteProps) {
                Prop.SetMaterial(clean);
                // 若文件 MechanicalModeling 为空、但 Custom「材料」/「Material」仍有旧值且用户显式清空为 ""，
                // 必须保留 MaterialEdited=true，确保写入时一并清空 Custom「材料」防止重载后旧材料反弹。
                if (!Prop.MaterialEdited && clean.Length == 0 && OrigCustomMaterial().Length > 0) {
                    Prop.MaterialEdited = true;
                    Prop.EditedMaterial = "";
                }
                foreach (var ek in Prop.Edited.Keys.ToList()) {
                    if (WorkbenchRules.IsMaterialField(ek)) Prop.Edited.Remove(ek);
                }
            }
            ReclassifyIfAuto();
        }

        public void CommitMaterial(string writtenMaterial) {
            string clean = PropCardRow.Clean(writtenMaterial);
            Prop.CommitMaterial(clean);
            Bom.Material = clean;
            Bom.BaselineMaterial = clean;
            Bom.BaselineMaterialLoaded = true;
            ReclassifyIfAuto();
        }

        public void ReclassifyIfAuto() {
            if (IsDraftOnly || Bom.CategoryManual) return;
            string reason;
            Bom.Category = BomRules.ClassifyCategory(Bom, out reason);
            Bom.CategoryReason = reason;
        }

        static bool IsStandardCanonical(string field, string canonicalKey) {
            var spec = PropCardStandardProps.Find(field);
            return spec != null && string.Equals(spec.CanonicalKey, canonicalKey, StringComparison.Ordinal);
        }

        // 批量改名按模板生成时用的实时属性字典（包含当前表里改过但尚未落盘的值！）
        public Dictionary<string, string> EffectiveTemplateProps() {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in Prop.Original) d[kv.Key] = kv.Value ?? "";
            foreach (var kv in Prop.StandardOriginal) {
                string val = Prop.Value(kv.Key);
                d[kv.Key] = val;
                var spec = PropCardStandardProps.Find(kv.Key);
                if (spec != null) {
                    for (int i = 0; i < spec.ComNames.Length; i++) {
                        string alias = spec.ComNames[i];
                        if (!string.IsNullOrWhiteSpace(val) || !d.ContainsKey(alias) || string.IsNullOrWhiteSpace(d[alias])) {
                            d[alias] = val;
                        }
                    }
                }
            }
            foreach (var kv in Prop.Edited) {
                string val = kv.Value ?? "";
                d[kv.Key] = val;
                var spec = PropCardStandardProps.Find(kv.Key);
                if (spec != null) {
                    d[spec.CanonicalKey] = val;
                    for (int i = 0; i < spec.ComNames.Length; i++) d[spec.ComNames[i]] = val;
                }
            }
            string dno = GetPropValue("图号");
            string pName = GetPropValue("零件名称");
            PutIfNonEmpty(d, "图号", dno);
            PutIfNonEmpty(d, "零件名称", pName);
            PutIfNonEmpty(d, "零件名", pName);
            PutIfNonEmpty(d, "材料", Bom.Material);
            PutIfNonEmpty(d, "Material", Bom.Material);
            PutIfNonEmpty(d, "表面处理", GetPropValue("表面处理"));
            PutIfNonEmpty(d, "批次", GetPropValue("批次"));
            PutIfNonEmpty(d, "优先等级", GetPropValue("优先等级"));
            if (Bom.QuantityBlank || !string.IsNullOrEmpty(Bom.QuantityInvalid) || Bom.Quantity <= 0) d.Remove("数量");
            else d["数量"] = Bom.Quantity.ToString();
            return d;
        }

        static void PutIfNonEmpty(Dictionary<string, string> d, string key, string value) {
            if (!string.IsNullOrWhiteSpace(value)) d[key] = value.Trim();
        }

        public void RevertAllEdits() {
            Rename.Revert();
            CompanionProblem = "";
            if (Prop.Dirty) {
                Prop.Edited.Clear();
                Prop.ClearMaterialEdit();
                SyncBomFromPropOriginal();
            }
        }

        internal string OrigPropValue(string field) {
            string canonical = WorkbenchRules.CanonicalCoreField(field);
            var aliases = WorkbenchRules.OrderedAliasGroup(canonical, PreferredPropKeys);
            for (int i = 0; i < aliases.Length; i++) {
                string v;
                if (Prop.Original.TryGetValue(aliases[i], out v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            for (int i = 0; i < aliases.Length; i++) {
                string raw;
                if (Prop.Original.TryGetValue(aliases[i], out raw)) return raw ?? "";
            }
            return "";
        }

        internal string OrigCategoryPropValue() {
            var keys = WorkbenchRules.OrderedKeys(new[] { "零件八大类", "八大类类别", "八大类" }, PreferredPropKeys);
            for (int i = 0; i < keys.Length; i++) {
                string v;
                if (Prop.Original.TryGetValue(keys[i], out v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return "";
        }

        string OrigCustomMaterial() {
            string fallback = "";
            foreach (var kv in Prop.Original) {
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

        public void SyncBomFromPropOriginal() {
            string fileBase = "";
            try { fileBase = Path.GetFileNameWithoutExtension(Bom.ModelPath ?? "") ?? ""; } catch { }
            string dno = OrigPropValue("图号");
            if (dno.Length == 0) Bom.DrawingNo = fileBase;
            else if (WorkbenchRules.ShouldPreferFileNameDrawingNo(Bom.ModelPath, dno)) Bom.DrawingNo = WorkbenchRules.PreferredFileNameDrawingNo(Bom.ModelPath);
            else Bom.DrawingNo = dno;
            string pName = OrigPropValue("零件名称");
            Bom.PartName = pName.Length > 0 ? pName : Bom.DrawingNo;
            Bom.QuantityBlank = false;
            Bom.QuantityInvalid = "";
            string qty = OrigPropValue("数量");
            int q;
            if (int.TryParse(qty, out q) && q > 0) {
                Bom.PropQuantity = q;
                Bom.Quantity = q;
            } else {
                Bom.PropQuantity = 0;
                Bom.Quantity = Math.Max(1, Bom.OccCount);
            }
            Bom.SurfaceTreatment = OrigPropValue("表面处理");
            string batch = OrigPropValue("批次");
            Bom.Batch = batch.Length > 0 ? batch : "第一批";
            string prio = OrigPropValue("优先等级");
            Bom.Priority = prio.Length > 0 ? prio : "A";
            string propMat = PropCardRow.Clean(Prop.Material);
            Bom.Material = propMat.Length > 0 ? propMat : OrigCustomMaterial();
            int origCat = BomRules.ParseCategory(OrigCategoryPropValue());
            if (origCat >= 1 && origCat <= 8) {
                Bom.Category = origCat;
                Bom.CategoryManual = true;
                Bom.CategoryReason = "来自属性卡";
            } else {
                Bom.CategoryManual = false;
                ReclassifyIfAuto();
            }
            Bom.ProjectNameHint = ResolveOrigProjectNameHint();
            Bom.DesignerHint = ResolveOrigDesignerHint("");
        }

        string ResolveOrigProjectNameHint() {
            string rawProj;
            if (Prop.Original.TryGetValue("项目名称", out rawProj) && !string.IsNullOrWhiteSpace(rawProj)) return rawProj.Trim();
            if (Prop.TryGetStandardOriginal("项目名", out rawProj) && rawProj.Length > 0) return rawProj;
            return "";
        }

        string ResolveOrigDesignerHint(string fallbackSummaryAuthor) {
            var authorSpec = PropCardStandardProps.Find("作者");
            var designerKeys = WorkbenchRules.OrderedKeys(new[] { "设计", "作者", "Author", "设计者" }, PreferredPropKeys);
            for (int i = 0; i < designerKeys.Length; i++) {
                string dk = designerKeys[i];
                if (IsStandardCanonical(dk, "作者")) {
                    string stdAuth;
                    if (Prop.TryGetStandardOriginal("作者", out stdAuth) && stdAuth.Length > 0 && !PropCardStandardProps.IsGenericUser(stdAuth)) {
                        return stdAuth;
                    }
                    string custAuth = Prop.FindOriginalForSpec(authorSpec, null);
                    if (custAuth.Length > 0 && !PropCardStandardProps.IsGenericUser(custAuth)) {
                        return custAuth;
                    }
                    continue;
                }
                string dv;
                if (Prop.Original.TryGetValue(dk, out dv) && !string.IsNullOrWhiteSpace(dv) && !PropCardStandardProps.IsGenericUser(dv)) {
                    return dv.Trim();
                }
            }
            string stdFallback;
            if (Prop.TryGetStandardOriginal("作者", out stdFallback) && stdFallback.Length > 0 && !PropCardStandardProps.IsGenericUser(stdFallback)) {
                return stdFallback;
            }
            string custFallback = Prop.FindOriginalForSpec(authorSpec, null);
            if (custFallback.Length > 0 && !PropCardStandardProps.IsGenericUser(custFallback)) {
                return custFallback;
            }
            if (!string.IsNullOrWhiteSpace(fallbackSummaryAuthor) && !PropCardStandardProps.IsGenericUser(fallbackSummaryAuthor)) {
                return fallbackSummaryAuthor.Trim();
            }
            return "";
        }

        // 从 CAD 外部刷新该行的最新属性（例如用户在天工属性卡修改了零件名/图号/材料/作者后切回工作台）：
        //   · 实时更新 Prop.Original、Prop.StandardOriginal、Bom.RawCustomProps、Bom.RawStandardProps 与材料；
        //   · 保留工作台里用户尚未落盘的 Edited 修改（若外部新值已与待写入值一致则自动消脏）；
        //   · 仅更新未被用户编辑的 Bom 核心字段，返回是否有可见内容变化。
        public bool MergeExternalProps(IDictionary<string, string> freshCustom, string freshMaterial, string freshSummaryAuthor, string readProblem) {
            return MergeExternalProps(freshCustom, null, freshMaterial, Bom.HasMechanicalMaterialSlot, freshSummaryAuthor, readProblem);
        }

        public bool MergeExternalProps(IDictionary<string, string> freshCustom, string freshMaterial, bool hasMechanicalMaterialSlot, string freshSummaryAuthor, string readProblem) {
            return MergeExternalProps(freshCustom, null, freshMaterial, hasMechanicalMaterialSlot, freshSummaryAuthor, readProblem);
        }

        public bool MergeExternalProps(IDictionary<string, string> freshCustom, IDictionary<string, string> freshStandard, string freshMaterial, bool hasMechanicalMaterialSlot, string freshSummaryAuthor, string readProblem) {
            if (IsDraftOnly) return false;
            bool changed = false;
            bool hadProblem = Prop.Problem.Length > 0 || Bom.ReadProblem.Length > 0;
            string nextProb = readProblem ?? "";
            if (!string.Equals(Prop.Problem, nextProb, StringComparison.Ordinal) || !string.Equals(Bom.ReadProblem, nextProb, StringComparison.Ordinal)) {
                Prop.Problem = nextProb;
                Bom.ReadProblem = nextProb;
                changed = true;
            }
            if (nextProb.Length > 0 || freshCustom == null) return changed;

            Bom.HasMechanicalMaterialSlot = hasMechanicalMaterialSlot;
            var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in freshCustom) {
                if (!string.IsNullOrEmpty(kv.Key) && !normalized.ContainsKey(kv.Key)) {
                    normalized[kv.Key] = PropCardRow.Clean(kv.Value);
                }
            }

            if (Prop.Original.Count != normalized.Count) {
                changed = true;
            } else {
                foreach (var kv in normalized) {
                    string oldVal;
                    if (!Prop.Original.TryGetValue(kv.Key, out oldVal) || !string.Equals(oldVal ?? "", kv.Value, StringComparison.Ordinal)) {
                        changed = true;
                        break;
                    }
                }
            }

            Dictionary<string, string> normalizedStd = null;
            if (freshStandard != null) {
                normalizedStd = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in freshStandard) {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    var sp = PropCardStandardProps.Find(kv.Key);
                    string ck = sp != null ? sp.CanonicalKey : kv.Key;
                    if (!normalizedStd.ContainsKey(ck)) normalizedStd[ck] = PropCardRow.Clean(kv.Value);
                }
                if (Prop.StandardOriginal.Count != normalizedStd.Count) {
                    changed = true;
                } else {
                    foreach (var kv in normalizedStd) {
                        string oldStd;
                        if (!Prop.StandardOriginal.TryGetValue(kv.Key, out oldStd) || !string.Equals(oldStd ?? "", kv.Value, StringComparison.Ordinal)) {
                            changed = true;
                            break;
                        }
                    }
                }
            }

            string oldPropMat = PropCardRow.Clean(Prop.Material);
            string oldDisplayMat = oldPropMat.Length > 0 ? oldPropMat : OrigCustomMaterial();
            string mmMat = PropCardRow.Clean(freshMaterial);
            string customMat = "";
            string cm;
            if (normalized.TryGetValue("材料", out cm) && cm.Length > 0) customMat = cm;
            else if (normalized.TryGetValue("Material", out cm) && cm.Length > 0) customMat = cm;

            // 有 MechanicalModeling 材料槽位时以该槽位为真实 CAD 基线材料（槽位空而 Custom 非空时保持 Prop.Material="" 以便识别未同步）；
            // 真正缺少该槽位的模板（如 GB 公制装配.asm）则以 Custom「材料」为权威材料。
            string cadMat = hasMechanicalMaterialSlot ? mmMat : (mmMat.Length > 0 ? mmMat : customMat);
            string displayMat = mmMat.Length > 0 ? mmMat : customMat;
            string cleanEditedMat = PropCardRow.Clean(Prop.EditedMaterial);
            // 若用户待写入的是清空材料（""），需等 CAD 的 MechanicalModeling 与 Custom「材料」均已清空才消脏，防止未写清空被外部刷新吞掉
            bool editedMatCaughtUp = Prop.MaterialEdited
                && string.Equals(cadMat, cleanEditedMat, StringComparison.Ordinal)
                && (cleanEditedMat.Length > 0 || customMat.Length == 0);
            Bom.BaselineMaterial = cadMat;
            Bom.BaselineMaterialLoaded = true;
            if (!string.Equals(Prop.Material ?? "", cadMat, StringComparison.Ordinal)) {
                Prop.Material = cadMat;
                if (Prop.MaterialEdited) {
                    if (editedMatCaughtUp) {
                        Prop.ClearMaterialEdit();
                        Bom.Material = cadMat;
                    }
                } else if (displayMat.Length > 0 || !string.IsNullOrEmpty(Bom.Material)) {
                    Bom.Material = displayMat;
                }
                changed = true;
            } else if (editedMatCaughtUp) {
                Prop.ClearMaterialEdit();
                Bom.Material = cadMat;
                changed = true;
            } else if (!Prop.MaterialEdited && !string.Equals(PropCardRow.Clean(Bom.Material), displayMat, StringComparison.Ordinal)) {
                bool shouldAdoptDisplay = (hadProblem && displayMat.Length > 0)
                    || (string.IsNullOrEmpty(Bom.Material) && displayMat.Length > 0)
                    || (!hadProblem && string.Equals(PropCardRow.Clean(Bom.Material), oldDisplayMat, StringComparison.Ordinal));
                if (shouldAdoptDisplay) {
                    Bom.Material = displayMat;
                    changed = true;
                }
            }

            if (!changed) return false;

            Prop.Original.Clear();
            Bom.RawCustomProps.Clear();
            foreach (var kv in normalized) {
                Prop.Original[kv.Key] = kv.Value;
                Bom.RawCustomProps[kv.Key] = kv.Value;
            }
            if (normalizedStd != null) {
                Prop.StandardOriginal.Clear();
                Bom.RawStandardProps.Clear();
                foreach (var kv in normalizedStd) {
                    Prop.StandardOriginal[kv.Key] = kv.Value;
                    Bom.RawStandardProps[kv.Key] = kv.Value;
                }
            }

            // 若用户在工作台里编辑过的值现在已与 CAD 里的原值一致，自动消脏
            foreach (var ek in Prop.Edited.Keys.ToList()) {
                string ev = Prop.Edited[ek] ?? "";
                var sp = PropCardStandardProps.Find(ek);
                string stdVal;
                if (sp != null && Prop.StandardOriginal.TryGetValue(sp.CanonicalKey, out stdVal)) {
                    bool allCustMatch = true;
                    foreach (var okv in Prop.Original) {
                        bool hit = string.Equals(okv.Key, ek, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(okv.Key, sp.CanonicalKey, StringComparison.OrdinalIgnoreCase);
                        if (!hit) {
                            for (int ci = 0; ci < sp.ComNames.Length; ci++) {
                                if (string.Equals(okv.Key, sp.ComNames[ci], StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                            }
                        }
                        if (hit && !string.Equals(PropCardRow.Clean(okv.Value), ev, StringComparison.Ordinal)) {
                            allCustMatch = false;
                            break;
                        }
                    }
                    if (string.Equals(PropCardRow.Clean(stdVal), ev, StringComparison.Ordinal) && allCustMatch) {
                        Prop.Edited.Remove(ek);
                    }
                    continue;
                }
                string ov;
                bool had = Prop.Original.TryGetValue(ek, out ov);
                if ((had && string.Equals(ov ?? "", ev, StringComparison.Ordinal)) || (!had && ev.Length == 0)) {
                    Prop.Edited.Remove(ek);
                }
            }

            // 同步未被用户编辑的 Bom 核心字段
            if (!IsPropEdited("图号")) {
                string fileBase = "";
                try { fileBase = Path.GetFileNameWithoutExtension(Bom.ModelPath ?? "") ?? ""; } catch { }
                string dno = OrigPropValue("图号");
                if (dno.Length == 0) Bom.DrawingNo = fileBase;
                else if (WorkbenchRules.ShouldPreferFileNameDrawingNo(Bom.ModelPath, dno)) Bom.DrawingNo = WorkbenchRules.PreferredFileNameDrawingNo(Bom.ModelPath);
                else Bom.DrawingNo = dno;
            }
            if (!IsPropEdited("零件名称")) {
                string pName = OrigPropValue("零件名称");
                Bom.PartName = pName.Length > 0 ? pName : Bom.DrawingNo;
            }
            if (!IsPropEdited("数量")) {
                Bom.QuantityBlank = false;
                Bom.QuantityInvalid = "";
                string qty = OrigPropValue("数量");
                int q;
                if (int.TryParse(qty, out q) && q > 0) {
                    Bom.PropQuantity = q;
                    Bom.Quantity = q;
                } else {
                    Bom.PropQuantity = 0;
                    Bom.Quantity = Math.Max(1, Bom.OccCount);
                }
            }
            if (!IsPropEdited("表面处理")) {
                Bom.SurfaceTreatment = OrigPropValue("表面处理");
            }
            if (!IsPropEdited("批次")) {
                string batch = OrigPropValue("批次");
                Bom.Batch = batch.Length > 0 ? batch : "第一批";
            }
            if (!IsPropEdited("优先等级")) {
                string prio = OrigPropValue("优先等级");
                Bom.Priority = prio.Length > 0 ? prio : "A";
            }
            if (!IsCategoryEdited) {
                int extCat = BomRules.ParseCategory(OrigCategoryPropValue());
                if (extCat >= 1 && extCat <= 8) {
                    Bom.Category = extCat;
                    Bom.CategoryManual = true;
                    Bom.CategoryReason = "来自属性卡";
                } else if (Bom.CategoryManual && string.Equals(Bom.CategoryReason, "来自属性卡", StringComparison.Ordinal)) {
                    Bom.CategoryManual = false;
                }
            }
            if (!IsPropEdited("项目名称") && !IsPropEdited("项目名")) {
                Bom.ProjectNameHint = ResolveOrigProjectNameHint();
            }
            if (!Prop.IsEditedAnyAlias(PropCardStandardProps.Find("作者")) && !IsPropEdited("设计")) {
                Bom.DesignerHint = ResolveOrigDesignerHint(freshSummaryAuthor);
            }
            ReclassifyIfAuto();
            return true;
        }

        public void RefreshCompanions(Func<string, bool> exists) {
            if (exists == null) exists = File.Exists;
            if (IsDraftOnly) {
                Bom.DraftPath = Bom.ModelPath;
                HasCfgFollower = false;
                return;
            }
            string dft = "";
            try {
                string cand = Path.ChangeExtension(Bom.ModelPath, ".dft");
                if (exists(cand)) dft = cand;
            } catch { }
            Bom.DraftPath = dft;

            HasCfgFollower = false;
            if (Bom.IsAssembly) {
                try {
                    string cfg = Path.ChangeExtension(Bom.ModelPath, ".cfg");
                    if (exists(cfg)) HasCfgFollower = true;
                } catch { }
            }
        }

        public WorkbenchRowSnapshot CaptureSnapshot() {
            return new WorkbenchRowSnapshot {
                Selected = Bom.Selected,
                IncludeInCodeRequest = Bom.IncludeInCodeRequest,
                NewBase = Rename.NewBase,
                EditedProps = new Dictionary<string, string>(Prop.Edited, StringComparer.Ordinal),
                MaterialEdited = Prop.MaterialEdited,
                EditedMaterial = Prop.EditedMaterial ?? "",
                PartName = Bom.PartName,
                DrawingNo = Bom.DrawingNo,
                Material = Bom.Material,
                Quantity = Bom.Quantity,
                QuantityBlank = Bom.QuantityBlank,
                QuantityInvalid = Bom.QuantityInvalid ?? "",
                SurfaceTreatment = Bom.SurfaceTreatment,
                Batch = Bom.Batch,
                Priority = Bom.Priority,
                Category = Bom.Category,
                CategoryManual = Bom.CategoryManual,
                CategoryReason = Bom.CategoryReason,
                ChangeReason = Bom.ChangeReason,
                Remark = Bom.Remark,
                Code = Bom.Code,
                LookupDrawingNo = Bom.LookupDrawingNo,
                LookupPartName = Bom.LookupPartName,
                DesignerHint = Bom.DesignerHint,
                ProjectNameHint = Bom.ProjectNameHint
            };
        }

        public void RestoreSnapshot(WorkbenchRowSnapshot s) {
            if (s == null) return;
            Bom.Selected = s.Selected;
            Bom.IncludeInCodeRequest = s.IncludeInCodeRequest;
            Rename.SetNewBase(s.NewBase);
            Prop.Edited.Clear();
            if (s.EditedProps != null) {
                foreach (var kv in s.EditedProps) Prop.Edited[kv.Key] = kv.Value;
            }
            Prop.MaterialEdited = s.MaterialEdited;
            Prop.EditedMaterial = s.EditedMaterial ?? "";
            Bom.PartName = s.PartName;
            Bom.DrawingNo = s.DrawingNo;
            Bom.Material = s.Material;
            Bom.Quantity = s.Quantity;
            Bom.QuantityBlank = s.QuantityBlank;
            Bom.QuantityInvalid = s.QuantityInvalid ?? "";
            Bom.SurfaceTreatment = s.SurfaceTreatment;
            Bom.Batch = s.Batch;
            Bom.Priority = s.Priority;
            Bom.Category = s.Category;
            Bom.CategoryManual = s.CategoryManual;
            Bom.CategoryReason = s.CategoryReason;
            Bom.ChangeReason = s.ChangeReason;
            Bom.Remark = s.Remark;
            Bom.Code = s.Code;
            Bom.LookupDrawingNo = s.LookupDrawingNo;
            Bom.LookupPartName = s.LookupPartName;
            Bom.DesignerHint = s.DesignerHint;
            Bom.ProjectNameHint = s.ProjectNameHint;
        }
    }

    public sealed class WorkbenchRowSnapshot {
        public bool Selected;
        public bool IncludeInCodeRequest = true;
        public string NewBase = "";
        public Dictionary<string, string> EditedProps;
        public bool MaterialEdited;
        public string EditedMaterial = "";
        public string PartName = "";
        public string DrawingNo = "";
        public string Material = "";
        public int Quantity;
        public bool QuantityBlank;
        public string QuantityInvalid = "";
        public string SurfaceTreatment = "";
        public string Batch = "";
        public string Priority = "";
        public int Category;
        public bool CategoryManual;
        public string CategoryReason = "";
        public string ChangeReason = "";
        public string Remark = "";
        public string Code = "";
        public string LookupDrawingNo = "";
        public string LookupPartName = "";
        public string DesignerHint = "";
        public string ProjectNameHint = "";
    }

    public static class WorkbenchRules {
        // 已经放在表格固定核心区的 6 个共用属性（属性卡扩展区自动去重，不出现重复列）
        public static readonly string[] CoreSharedPropFields = {
            "零件名称", "图号", "数量", "表面处理", "批次", "优先等级"
        };
        // 已被固定核心列按别名承接的同类属性名（避免默认同时出现「优先等级」与「加工优先等级」两列互相覆盖 Bom.Priority）
        static readonly string[] CoreSharedPropAliases = {
            "零件名", "零件图号", "材料处理", "加工优先等级"
        };
        // 核心列别名组（首项为规范字段名，其余为等价别名；写入属性时同步更新所有命中键，彻底解决模板「零件名称」与天工属性卡「零件名」不一致）
        static readonly string[][] CorePropAliasGroups = {
            new[] { "零件名称", "零件名" },
            new[] { "图号", "零件图号" },
            new[] { "表面处理", "材料处理" },
            new[] { "优先等级", "加工优先等级" }
        };

        public static string CanonicalCoreField(string field) {
            if (string.IsNullOrEmpty(field)) return "";
            for (int i = 0; i < CorePropAliasGroups.Length; i++) {
                var group = CorePropAliasGroups[i];
                for (int j = 0; j < group.Length; j++) {
                    if (string.Equals(group[j], field, StringComparison.Ordinal)) return group[0];
                }
            }
            return field;
        }

        public static string[] CoreAliasGroup(string field) {
            if (string.IsNullOrEmpty(field)) return new string[0];
            for (int i = 0; i < CorePropAliasGroups.Length; i++) {
                var group = CorePropAliasGroups[i];
                for (int j = 0; j < group.Length; j++) {
                    if (string.Equals(group[j], field, StringComparison.Ordinal)) return group;
                }
            }
            return new[] { field };
        }

        // 按天工属性卡（Property.xml）启用的首选键重排别名顺序：
        // 当文件同时存在「零件名称=旧值」与天工属性卡刚改过的「零件名=新值」时，始终优先读取属性卡对应的「零件名」（同理「优先等级」优先于「加工优先等级」）。
        public static string[] OrderedAliasGroup(string field, ICollection<string> preferredKeys) {
            return OrderedKeys(CoreAliasGroup(field), preferredKeys);
        }

        public static string[] OrderedKeys(string[] keys, ICollection<string> preferredKeys) {
            if (keys == null || keys.Length <= 1 || preferredKeys == null || preferredKeys.Count == 0) {
                return keys ?? new string[0];
            }
            var preferred = new List<string>(keys.Length);
            var rest = new List<string>(keys.Length);
            for (int i = 0; i < keys.Length; i++) {
                if (preferredKeys.Contains(keys[i])) preferred.Add(keys[i]);
                else rest.Add(keys[i]);
            }
            if (preferred.Count == 0 || rest.Count == 0) return keys;
            preferred.AddRange(rest);
            return preferred.ToArray();
        }

        // 常用机械工程字段下拉联想词库（用于单元格编辑自动补全，仍支持自由输入任意值）
        public static readonly string[] SuggestedMaterials = {
            "45#", "45#钢", "Q235-B", "Q235A", "AL6061", "AL6061-T6", "AL5052", "AL7075",
            "SUS304", "SUS316", "Cr12MoV", "SKD11", "40Cr", "SPCC", "SGCC", "SECC",
            "POM", "白色POM", "黑色POM", "PC", "防静电PC", "电木", "尼龙", "MC尼龙", "FR4", "PEEK", "6063-T5"
        };
        public static readonly string[] SuggestedSurfaceTreatments = {
            "无", "本色阳极氧化", "黑色阳极氧化", "硬质阳极氧化", "镀镍", "镀化学镍",
            "镀铬", "镀硬铬", "发黑", "镀锌", "镀蓝白锌", "哑光喷塑RAL9003", "喷粉",
            "喷塑", "烤漆", "拉丝", "抛光", "调质", "高频淬火", "真空淬火", "氮化"
        };
        public static readonly string[] SuggestedBatches = {
            "第一批", "第二批", "第三批", "第四批", "补单", "变更"
        };
        public static readonly string[] SuggestedPriorities = {
            "A", "B", "C", "紧急", "加急", "正常"
        };
        public static readonly string[] SuggestedChangeReasons = {
            "新增", "设变", "尺寸变更", "材质变更", "补单", "加急"
        };

        public static string[] BuildSuggestions(IEnumerable<string> presets, IEnumerable<string> existingValues) {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (presets != null) {
                foreach (var s in presets) {
                    string t = (s ?? "").Trim();
                    if (t.Length > 0 && seen.Add(t)) list.Add(t);
                }
            }
            if (existingValues != null) {
                foreach (var s in existingValues) {
                    string t = (s ?? "").Trim();
                    if (t.Length > 0 && seen.Add(t)) list.Add(t);
                }
            }
            return list.ToArray();
        }

        public static bool IsCoreSharedField(string field) {
            for (int i = 0; i < CoreSharedPropFields.Length; i++) {
                if (string.Equals(CoreSharedPropFields[i], field, StringComparison.Ordinal)) return true;
            }
            for (int i = 0; i < CoreSharedPropAliases.Length; i++) {
                if (string.Equals(CoreSharedPropAliases[i], field, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        public static bool IsMaterialField(string field) {
            return string.Equals(field, "材料", StringComparison.Ordinal)
                || string.Equals(field, "Material", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsCategoryPropField(string field) {
            return string.Equals(field, "零件八大类", StringComparison.Ordinal)
                || string.Equals(field, "八大类类别", StringComparison.Ordinal)
                || string.Equals(field, "八大类", StringComparison.Ordinal);
        }

        // 判断是否应以当前模型文件名（或其中嵌入的公司图号前缀）覆盖陈旧的属性卡图号：
        //   1. 文件名本身就是纯粹的公司标准图号（如 SK26.01-L0-OP10-01-100.psm），且与 Custom["图号"] 不一致：
        //      覆盖陈旧中文名（手柄盒）、旧项目另存零件（SK25.08-OLD-005）以及独立批量改名/资源管理器改号（...-100 → ...-101）；
        //   2. 文件名为「图号+中文名」（如 SK26.01-SD-15-009 气缸支架）时：
        //      · 若文件名开头的公司图号前缀与 Custom["图号"] 一致（SK26.01-SD-15-009），保留 Custom["图号"]；
        //      · 若文件从旧项目复制或外部改号导致开头公司图号前缀已变（如 SK26.01-SD-15-010 气缸支架，而 Custom["图号"] 仍为 SK25.08-OLD-005 / SK26.01-SD-15-009 / 手柄盒），
        //        优先采用新文件名中的公司图号前缀（SK26.01-SD-15-010）。
        public static bool ShouldPreferFileNameDrawingNo(string modelPath, string customDrawingNo) {
            string dno = (customDrawingNo ?? "").Trim();
            if (dno.Length == 0 || string.IsNullOrEmpty(modelPath)) return false;
            string fileBase = "";
            try { fileBase = Path.GetFileNameWithoutExtension(modelPath) ?? ""; } catch { }
            fileBase = fileBase.Trim();
            if (fileBase.Length == 0 || string.Equals(fileBase, dno, StringComparison.OrdinalIgnoreCase)) return false;
            if (BomRules.IsPureCompanyDrawingNumber(fileBase)) return true;
            string fileCode = BomRules.ExtractCompanyDrawingNumber(fileBase);
            if (fileCode.Length > 0) {
                return !string.Equals(fileCode, dno, StringComparison.OrdinalIgnoreCase);
            }
            return BomRules.HasCompanyDrawingNumber(fileBase) && !BomRules.HasCompanyDrawingNumber(dno);
        }

        public static string PreferredFileNameDrawingNo(string modelPath) {
            if (string.IsNullOrEmpty(modelPath)) return "";
            string fileBase = "";
            try { fileBase = Path.GetFileNameWithoutExtension(modelPath) ?? ""; } catch { }
            fileBase = fileBase.Trim();
            if (fileBase.Length == 0) return "";
            string fileCode = BomRules.ExtractCompanyDrawingNumber(fileBase);
            return fileCode.Length > 0 ? fileCode : fileBase;
        }

        public static List<string> ExtraPropFields(IEnumerable<string> configuredFields) {
            var list = new List<string>();
            if (configuredFields == null) return list;
            foreach (string raw in configuredFields) {
                string f = (raw ?? "").Trim();
                if (f.Length == 0 || IsCoreSharedField(f) || IsMaterialField(f) || list.Contains(f)) continue;
                list.Add(f);
            }
            return list;
        }

        public static WorkbenchRow CreateRow(BomItem bom, Func<string, bool> exists) {
            return CreateRow(bom, exists, null);
        }

        public static WorkbenchRow CreateRow(BomItem bom, Func<string, bool> exists, ICollection<string> preferredPropKeys) {
            if (exists == null) exists = File.Exists;
            string path = bom.ModelPath ?? "";
            string origMat = bom.BaselineMaterialLoaded ? (bom.BaselineMaterial ?? "") : (bom.Material ?? "");
            var prop = new PropCardRow {
                Path = path,
                Material = PropCardRow.Clean(origMat),
                Problem = bom.ReadProblem ?? "",
                Locked = LockReason(path, false)
            };
            foreach (var kv in bom.RawCustomProps) {
                if (!prop.Original.ContainsKey(kv.Key)) prop.Original[kv.Key] = kv.Value ?? "";
            }
            foreach (var kv in bom.RawStandardProps) {
                var sp = PropCardStandardProps.Find(kv.Key);
                string ck = sp != null ? sp.CanonicalKey : kv.Key;
                if (!string.IsNullOrEmpty(ck) && !prop.StandardOriginal.ContainsKey(ck)) {
                    prop.StandardOriginal[ck] = PropCardRow.Clean(kv.Value);
                }
            }
            var ren = new RenameRow {
                Path = path,
                Locked = LockReason(path, true)
            };
            var row = new WorkbenchRow(bom, prop, ren, preferredPropKeys);
            row.RefreshCompanions(exists);
            return row;
        }

        public static string LockReason(string path, bool checkReadOnly) {
            if (string.IsNullOrEmpty(path)) return "";
            try {
                string full = Path.GetFullPath(path);
                if (full.IndexOf("Standard Parts", StringComparison.OrdinalIgnoreCase) >= 0
                    || IsStandardPartsFolderPath(full)) {
                    return "标准件库里的共用文件，不修改";
                }
                foreach (var root in new[] {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                }) {
                    if (string.IsNullOrEmpty(root)) continue;
                    string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                        return "程序目录里的共用文件，不修改";
                    }
                }
                if (checkReadOnly && File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReadOnly) != 0) {
                    return "文件是只读的，不能改名";
                }
            } catch { }
            return "";
        }

        // 仅锁定目录段命中标准件库（如 \标准件\、\标准件库\）的共用文件，
        // 绝不把「非标准件」目录或文件名里含「标准件」字样的定制加工件误判为只读标准件库。
        static bool IsStandardPartsFolderPath(string fullPath) {
            if (string.IsNullOrEmpty(fullPath)) return false;
            string dir = "";
            try { dir = Path.GetDirectoryName(fullPath) ?? ""; } catch { }
            if (dir.Length == 0) return false;
            string[] segs = dir.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segs.Length; i++) {
                string seg = segs[i];
                if (seg.IndexOf("标准件", StringComparison.Ordinal) >= 0
                    && seg.IndexOf("非标准件", StringComparison.Ordinal) < 0) {
                    return true;
                }
            }
            return false;
        }

        // 构造完整的批量改名批次（主文件 + 可选跟随的同名 .dft / .cfg）并做重名与冲突校验
        public static List<RenameRow> BuildAndValidateRenameBatch(IList<WorkbenchRow> rows, bool followCompanions, Func<string, bool> exists, out int problemCount) {
            if (exists == null) exists = File.Exists;
            var batch = new List<RenameRow>();
            var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var companionMap = new Dictionary<RenameRow, WorkbenchRow>();

            foreach (var r in rows) {
                r.CompanionProblem = "";
                batch.Add(r.Rename);
                existingPaths.Add(r.Rename.Path);
            }

            if (followCompanions) {
                foreach (var r in rows) {
                    if (r.IsDraftOnly) continue;
                    var exts = r.Bom.IsAssembly ? new[] { ".dft", ".cfg" } : new[] { ".dft" };
                    foreach (string ext in exts) {
                        string compPath = "";
                        try { compPath = Path.ChangeExtension(r.Rename.Path, ext); } catch { }
                        if (string.IsNullOrEmpty(compPath) || existingPaths.Contains(compPath) || !exists(compPath)) continue;
                        existingPaths.Add(compPath);
                        var comp = new RenameRow {
                            Path = compPath,
                            Master = r.Rename,
                            Locked = LockReason(compPath, true)
                        };
                        batch.Add(comp);
                        companionMap[comp] = r;
                    }
                }
            }

            problemCount = RenameRules.Validate(batch, exists);
            foreach (var kv in companionMap) {
                if (kv.Key.Problem.Length > 0) {
                    var master = kv.Value;
                    string msg = "跟随" + kv.Key.Extension + "：" + kv.Key.Problem;
                    master.CompanionProblem = master.CompanionProblem.Length == 0 ? msg : master.CompanionProblem + "；" + msg;
                }
            }
            return batch;
        }

        static bool TryLookupMoved(IDictionary<string, string> moved, string path, out string to) {
            to = "";
            if (moved == null || string.IsNullOrEmpty(path)) return false;
            if (moved.TryGetValue(path, out to)) return true;
            string norm = "";
            try { norm = Path.GetFullPath(path); } catch { norm = path; }
            if (moved.TryGetValue(norm, out to)) return true;
            foreach (var kv in moved) {
                string kn = "";
                try { kn = Path.GetFullPath(kv.Key); } catch { kn = kv.Key; }
                if (string.Equals(kn, norm, StringComparison.OrdinalIgnoreCase)) {
                    to = kv.Value;
                    return true;
                }
            }
            return false;
        }

        // 改名落盘成功后同步所有行的路径（模型路径、配对 .dft 路径、属性卡路径），保留尚未写入的属性卡修改！
        // 当原文件原本无图号、当前/原图号等于旧文件名（包含连续改名未先写入属性的中间名）、
        // 或未手动指定图号而把文件改名为纯粹的公司标准图号（或从非编码名改名为公司图号）时，同步更新清单图号并将新图号记入待写入属性卡。
        public static void ApplyRenamedPaths(IList<WorkbenchRow> rows, IDictionary<string, string> moved, Func<string, bool> exists) {
            if (moved == null || moved.Count == 0) return;
            if (exists == null) exists = File.Exists;
            foreach (var r in rows) {
                string to;
                if (TryLookupMoved(moved, r.Rename.Path, out to)) {
                    string oldBase = Path.GetFileNameWithoutExtension(r.Rename.Path);
                    string newBase = Path.GetFileNameWithoutExtension(to);
                    r.Rename.Path = to;
                    r.Rename.Revert();
                    r.Prop.Path = to;
                    r.Bom.ModelPath = to;
                    if (!string.Equals(newBase, oldBase, StringComparison.Ordinal)) {
                        string origDno = r.OrigPropValue("图号");
                        string curDno = (r.Bom.DrawingNo ?? "").Trim();
                        bool editedDno = r.IsPropEdited("图号");
                        string oldCode = BomRules.ExtractCompanyDrawingNumber(oldBase);
                        string newCode = BomRules.ExtractCompanyDrawingNumber(newBase);
                        bool keepsCurCodeAsPrefix = curDno.Length > 0
                            && BomRules.HasCompanyDrawingNumber(curDno)
                            && !BomRules.IsPureCompanyDrawingNumber(newBase)
                            && newBase.Length > curDno.Length
                            && newBase.StartsWith(curDno, StringComparison.Ordinal)
                            && IsDrawingCodeSuffixSeparator(newBase[curDno.Length]);
                        bool curMatchedOldBase = curDno.Length == 0
                            || string.Equals(curDno, oldBase, StringComparison.OrdinalIgnoreCase);
                        bool curMatchedOldCode = oldCode.Length > 0
                            && string.Equals(curDno, oldCode, StringComparison.OrdinalIgnoreCase);
                        bool origMatchedOldBase = !editedDno
                            && string.Equals(origDno, oldBase, StringComparison.OrdinalIgnoreCase);
                        bool origMatchedOldCode = !editedDno
                            && oldCode.Length > 0
                            && string.Equals(origDno, oldCode, StringComparison.OrdinalIgnoreCase);
                        bool renamedToPureCompanyCode = !editedDno && BomRules.IsPureCompanyDrawingNumber(newBase);
                        bool renamedToNewCompanyCode = !editedDno
                            && newCode.Length > 0
                            && !string.Equals(newCode, curDno, StringComparison.OrdinalIgnoreCase);
                        bool renamedToCompanyCodeFromNonCode = !editedDno
                            && BomRules.HasCompanyDrawingNumber(newBase)
                            && !BomRules.HasCompanyDrawingNumber(curDno);
                        if (!keepsCurCodeAsPrefix) {
                            if (curMatchedOldBase || origMatchedOldBase || renamedToPureCompanyCode || renamedToCompanyCodeFromNonCode) {
                                r.SetPropValue("图号", newCode.Length > 0 ? newCode : newBase);
                            } else if ((curMatchedOldCode || origMatchedOldCode || renamedToNewCompanyCode) && newCode.Length > 0) {
                                r.SetPropValue("图号", newCode);
                            }
                        }
                    }
                }
                string newDraft;
                if (!string.IsNullOrEmpty(r.Bom.DraftPath) && TryLookupMoved(moved, r.Bom.DraftPath, out newDraft)) {
                    r.Bom.DraftPath = newDraft;
                } else {
                    r.RefreshCompanions(exists);
                }
                r.CompanionProblem = "";
            }
        }

        static bool IsDrawingCodeSuffixSeparator(char c) {
            return c == ' ' || c == '_' || c == '-' || c == '(' || c == '（' || c == '+';
        }

        // 计算某一行针对某核心字段应当同步写入的全部 Custom 属性键：
        //   1. 文件里已存在或已编辑的同组别名（防止留存旧值或空白孪生键）；
        //   2. 天工内置属性卡（IntelligentTool\Property.xml）实际读取的同组键（如「零件名」「优先等级」）；
        //   3. 用户在「属性列…」里显式配置的非规范别名（如「零件名」「加工优先等级」），或配置了规范字段名且文件尚无同组别名（或同时配置了多个同组别名）。
        public static List<string> TargetPropKeysFor(WorkbenchRow row, string field, IList<string> configuredFields, ICollection<string> hostPropCardFields) {
            string canonical = CanonicalCoreField(field);
            var group = CoreAliasGroup(canonical);
            var targets = new List<string>();
            if (group.Length <= 1) {
                if (canonical.Length > 0) targets.Add(canonical);
                return targets;
            }

            bool fileHasAnyAlias = false;
            bool fileHasOtherAlias = false;
            int configuredInGroup = 0;
            for (int i = 0; i < group.Length; i++) {
                string k = group[i];
                bool inFile = row != null && (row.Prop.Has(k) || row.Prop.IsEdited(k));
                if (inFile) {
                    fileHasAnyAlias = true;
                    if (i > 0) fileHasOtherAlias = true;
                }
                if (ContainsExact(configuredFields, k)) configuredInGroup++;
            }

            for (int i = 0; i < group.Length; i++) {
                string k = group[i];
                bool inFile = row != null && (row.Prop.Has(k) || row.Prop.IsEdited(k));
                bool inHostCard = hostPropCardFields != null && hostPropCardFields.Contains(k);
                bool inConfig = ContainsExact(configuredFields, k);
                bool want = inFile || inHostCard;
                if (!want && inConfig) {
                    // 非规范别名（如用户把「零件名」或「加工优先等级」放进 propcard-fields.tsv）始终写入；
                    // 规范名（如默认的「零件名称」）仅在文件尚未采用其它别名或配置了多个同组键时写入，避免给纯「零件名」装配额外造冗余键
                    if (i > 0 || !fileHasOtherAlias || configuredInGroup > 1) want = true;
                }
                if (want && !targets.Contains(k)) targets.Add(k);
            }

            if (targets.Count == 0) {
                targets.Add(fileHasAnyAlias && row != null ? row.PropKeyFor(canonical) : canonical);
            }
            return targets;
        }

        // 返回核心字段在写回属性卡时应当同步的值（null 表示无需自动回填）：
        //   · 用户显式改过的字段：原样返回（包含清空成 ""）；
        //   · 未显式改过但表里展示着有效默认值/推断值（如图号=文件名、数量=实例数、批次=第一批、优先等级=A，或某别名已有非空值）：
        //     返回该展示值，避免表格显示已填好、写入后文件属性卡却仍是空的；
        //   · 保护：若「零件名称」在文件里所有别名均为空且仅是公司图号文件名回退，不擅自把图号写进「零件名」。
        public static string SyncableCoreValue(WorkbenchRow row, string field, out bool isExplicitEdit) {
            isExplicitEdit = false;
            if (row == null) return null;
            string canonical = CanonicalCoreField(field);
            if (row.IsPropEdited(canonical)) {
                isExplicitEdit = true;
                return row.GetPropValue(canonical) ?? "";
            }
            if (canonical == "数量") {
                if (row.Bom.QuantityBlank || !string.IsNullOrEmpty(row.Bom.QuantityInvalid) || row.Bom.Quantity <= 0) return null;
            }
            string disp = (row.GetPropValue(canonical) ?? "").Trim();
            if (disp.Length == 0) return null;

            if (canonical == "零件名称") {
                bool anyNonEmptyOrig = false;
                var group = CoreAliasGroup(canonical);
                for (int i = 0; i < group.Length; i++) {
                    string ov;
                    if (row.Prop.Original.TryGetValue(group[i], out ov) && !string.IsNullOrWhiteSpace(ov)) {
                        anyNonEmptyOrig = true;
                        break;
                    }
                }
                if (!anyNonEmptyOrig) {
                    string baseName = "";
                    try { baseName = Path.GetFileNameWithoutExtension(row.Bom.ModelPath ?? "") ?? ""; } catch { }
                    if (baseName.Length > 0
                        && string.Equals(disp, baseName, StringComparison.OrdinalIgnoreCase)
                        && BomRules.HasCompanyDrawingNumber(disp)) {
                        return null;
                    }
                }
            }
            return disp;
        }

        // 复用 PropCardRow 的标准 OLE 属性与关联孪生属性（作者 ↔ 设计、版本号 ↔ 版本号1）统一脱节检测逻辑
        static List<KeyValuePair<string, string>> CollectUnsyncedStandardOrSiblingWrites(WorkbenchRow row) {
            if (row == null || !row.CanWriteProps) return new List<KeyValuePair<string, string>>();
            return row.Prop.CollectUnsyncedStandardOrSiblingWrites();
        }

        // 查询指定扩展字段是否存在待同步的标准属性或隐藏孪生键（如仅配置了「作者」/「Author」列而模板里的「设计」尚为空或 admin）
        public static bool TryGetUnsyncedStandardOrSiblingWrite(
            WorkbenchRow row,
            string field,
            IList<string> configuredFields,
            out string targetKey,
            out string desiredValue) {
            targetKey = "";
            desiredValue = "";
            if (row == null || !row.CanWriteProps || string.IsNullOrEmpty(field)) return false;
            return row.Prop.TryGetUnsyncedStandardOrSiblingWrite(field, configuredFields, out targetKey, out desiredValue);
        }

        // 列出该字段在表格里已展示（非空）但文件属性卡目标键中仍缺失、为空或滞留旧值的键（用于界面标示与写入判定）
        public static List<string> UnsyncedKeysForField(WorkbenchRow row, string field, IList<string> configuredFields, ICollection<string> hostPropCardFields) {
            var unsynced = new List<string>();
            if (row == null || !row.CanWriteProps || string.IsNullOrEmpty(field)) return unsynced;
            string canonical = CanonicalCoreField(field);
            if (IsCoreSharedField(canonical)) {
                bool isExplicitEdit;
                string syncVal = SyncableCoreValue(row, canonical, out isExplicitEdit);
                if (isExplicitEdit || string.IsNullOrEmpty(syncVal)) return unsynced;

                var targets = TargetPropKeysFor(row, canonical, configuredFields, hostPropCardFields);
                for (int i = 0; i < targets.Count; i++) {
                    string k = targets[i];
                    string origV;
                    bool hasOrig = row.Prop.Original.TryGetValue(k, out origV);
                    bool staleDrawingNo = canonical == "图号"
                        && hasOrig
                        && !string.IsNullOrWhiteSpace(origV)
                        && ShouldPreferFileNameDrawingNo(row.Bom.ModelPath, origV)
                        && !string.Equals(origV.Trim(), syncVal, StringComparison.Ordinal);
                    if (!hasOrig || string.IsNullOrWhiteSpace(origV) || staleDrawingNo) {
                        unsynced.Add(k);
                    }
                }
                return unsynced;
            }

            string targetKey, desiredVal;
            if (TryGetUnsyncedStandardOrSiblingWrite(row, field, configuredFields, out targetKey, out desiredVal)) {
                unsynced.Add(targetKey);
            }
            return unsynced;
        }

        public static bool IsFieldUnsynced(WorkbenchRow row, string field, IList<string> configuredFields, ICollection<string> hostPropCardFields) {
            return UnsyncedKeysForField(row, field, configuredFields, hostPropCardFields).Count > 0;
        }

        // 上次会话记忆恢复了手动指定的八大类、但尚未写入文件「零件八大类」属性卡
        public static bool IsCategoryUnsynced(WorkbenchRow row, ICollection<string> hostPropCardFields) {
            if (row == null || !row.CanWriteProps || row.IsCategoryEdited) return false;
            if (!row.Bom.CategoryManual || !string.Equals(row.Bom.CategoryReason, "记忆（上次手动指定）", StringComparison.Ordinal)) return false;
            if (row.Bom.Category < 1 || row.Bom.Category > 8) return false;
            bool hasTarget = row.Prop.Original.ContainsKey("零件八大类")
                || row.Prop.Original.ContainsKey("八大类类别")
                || row.Prop.Original.ContainsKey("八大类")
                || (hostPropCardFields != null && hostPropCardFields.Contains("零件八大类"));
            if (!hasTarget) return false;
            int fileCat = BomRules.ParseCategory(row.OrigCategoryPropValue());
            return fileCat != row.Bom.Category;
        }

        // 表格里展示的材料与文件当前实际材料不一致（如装配记忆恢复了上次手动改过的材料但尚未写入零件）
        public static bool IsMaterialUnsynced(WorkbenchRow row) {
            if (row == null || !row.CanWriteProps || row.IsMaterialEdited) return false;
            string disp = PropCardRow.Clean(row.Bom.Material);
            if (disp.Length == 0) return false;
            string orig = PropCardRow.Clean(row.Prop.Material);
            return !string.Equals(disp, orig, StringComparison.Ordinal);
        }

        // 计算某一行写入属性卡时是否需要同步写入「材料」字段（含 MechanicalModeling / 材料库与已有 Custom 同步）
        public static bool TryCollectMaterialWrite(WorkbenchRow row, bool includeUnsynced, out string materialValue) {
            materialValue = null;
            if (row == null || !row.CanWriteProps) return false;
            if (row.IsMaterialEdited) {
                materialValue = PropCardRow.Clean(row.Bom.Material);
                return true;
            }
            if (includeUnsynced && IsMaterialUnsynced(row)) {
                materialValue = PropCardRow.Clean(row.Bom.Material);
                return true;
            }
            return false;
        }

        public static bool HasUnsyncedCoreProps(WorkbenchRow row, IList<string> configuredFields, ICollection<string> hostPropCardFields) {
            if (row == null || !row.CanWriteProps) return false;
            if (IsMaterialUnsynced(row)) return true;
            if (IsCategoryUnsynced(row, hostPropCardFields)) return true;
            for (int i = 0; i < CoreSharedPropFields.Length; i++) {
                if (IsFieldUnsynced(row, CoreSharedPropFields[i], configuredFields, hostPropCardFields)) return true;
            }
            if (CollectUnsyncedStandardOrSiblingWrites(row).Count > 0) return true;
            return false;
        }

        // 计算某一行写入属性卡时需要写的字段（兼容 3 参旧签名）
        public static List<KeyValuePair<string, string>> CollectPropWrites(WorkbenchRow row, IList<string> configuredFields, bool fillMissing) {
            HashSet<string> ignored;
            return CollectPropWrites(row, configuredFields, fillMissing, null, false, out ignored);
        }

        // 完整写入集合计算：
        //   · 覆盖用户显式编辑的所有字段；
        //   · 同步核心 6 列的所有目标别名键（如同时写「零件名称」与「零件名」、「优先等级」与「加工优先等级」）；
        //   · 同步标准 OLE 属性与关联孪生键（如「作者」↔「设计」、「版本号」↔「版本号1」，修复遗留 Custom["作者"] 与 SummaryInformation["作者"]="admin" 脱节）；
        //   · 材料发生变更且文件已有 Custom「材料」/「Material」（或配置/属性卡显式包含）时一并同步更新，避免与 MechanicalModeling 脱节；
        //   · 把表格已展示但文件里尚为空/缺失/滞留旧非编码图号的核心默认值（图号 / 数量 / 批次 / 优先等级等）一并落盘，绝不用 fillMissing 写成空串；
        //   · overwriteKeys 明确列出允许覆盖已有键的集合（区别于 fillMissing 补齐的纯空占位键）。
        public static List<KeyValuePair<string, string>> CollectPropWrites(
            WorkbenchRow row,
            IList<string> configuredFields,
            bool fillMissing,
            ICollection<string> hostPropCardFields,
            bool includeUnsyncedCore,
            out HashSet<string> overwriteKeys) {
            overwriteKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<KeyValuePair<string, string>>();
            if (row == null || !row.CanWriteProps) return list;
            string matWriteVal;
            bool hasMatWrite = TryCollectMaterialWrite(row, includeUnsyncedCore, out matWriteVal);
            bool hasUnsynced = includeUnsyncedCore && HasUnsyncedCoreProps(row, configuredFields, hostPropCardFields);
            if (!row.PropDirty && !hasUnsynced && !hasMatWrite) return list;

            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 核心 6 列（统一处理显式编辑、别名同步、默认/回退值落盘、滞留旧图号更新与缺省补空）
            for (int i = 0; i < CoreSharedPropFields.Length; i++) {
                string cf = CoreSharedPropFields[i];
                var targets = TargetPropKeysFor(row, cf, configuredFields, hostPropCardFields);
                bool isExplicitEdit;
                string syncVal = SyncableCoreValue(row, cf, out isExplicitEdit);

                if (isExplicitEdit) {
                    for (int t = 0; t < targets.Count; t++) {
                        string k = targets[t];
                        if (added.Add(k)) {
                            list.Add(new KeyValuePair<string, string>(k, syncVal ?? ""));
                            overwriteKeys.Add(k);
                        }
                    }
                } else if (!string.IsNullOrEmpty(syncVal)) {
                    for (int t = 0; t < targets.Count; t++) {
                        string k = targets[t];
                        string origV;
                        bool hasOrig = row.Prop.Original.TryGetValue(k, out origV);
                        bool staleDrawingNo = cf == "图号"
                            && hasOrig
                            && !string.IsNullOrWhiteSpace(origV)
                            && ShouldPreferFileNameDrawingNo(row.Bom.ModelPath, origV)
                            && !string.Equals(origV.Trim(), syncVal, StringComparison.Ordinal);
                        if (!hasOrig || string.IsNullOrWhiteSpace(origV) || staleDrawingNo) {
                            if (added.Add(k)) {
                                list.Add(new KeyValuePair<string, string>(k, syncVal));
                                overwriteKeys.Add(k);
                            }
                        }
                    }
                } else if (fillMissing && AnyAliasConfigured(cf, configuredFields)) {
                    for (int t = 0; t < targets.Count; t++) {
                        string k = targets[t];
                        if (!row.Prop.Has(k) && added.Add(k)) {
                            list.Add(new KeyValuePair<string, string>(k, ""));
                        }
                    }
                }
            }

            // 1b. 材料自定义属性镜像同步：仅当文件本身已有 Custom「材料」/「Material」（含任意大小写如 MATERIAL）键、
            //     或属性卡/配置显式指定时才写 Custom，不给标准 SK 零件凭空制造冗余 Custom 键（标准零件材料主写入 MechanicalModeling / 天工材料表）。
            if (hasMatWrite) {
                foreach (var origKey in row.Prop.Original.Keys) {
                    if (IsMaterialField(origKey) && added.Add(origKey)) {
                        list.Add(new KeyValuePair<string, string>(origKey, matWriteVal ?? ""));
                        overwriteKeys.Add(origKey);
                    }
                }
                foreach (var editKey in row.Prop.Edited.Keys) {
                    if (IsMaterialField(editKey) && added.Add(editKey)) {
                        list.Add(new KeyValuePair<string, string>(editKey, matWriteVal ?? ""));
                        overwriteKeys.Add(editKey);
                    }
                }
                string[] matKeys = new[] { "材料", "Material" };
                for (int i = 0; i < matKeys.Length; i++) {
                    string mk = matKeys[i];
                    bool inHost = hostPropCardFields != null && hostPropCardFields.Contains(mk);
                    bool inConfig = ContainsExact(configuredFields, mk);
                    if ((inHost || inConfig) && added.Add(mk)) {
                        list.Add(new KeyValuePair<string, string>(mk, matWriteVal ?? ""));
                        overwriteKeys.Add(mk);
                    }
                }
            }

            // 2. 非核心扩展列显式编辑（按 configuredFields 顺序写入；fillMissing 延后到孪生同步之后，避免把待镜像的「设计」「版本号1」误补成 ""）
            if (configuredFields != null) {
                for (int i = 0; i < configuredFields.Count; i++) {
                    string f = (configuredFields[i] ?? "").Trim();
                    if (f.Length == 0 || IsCoreSharedField(f) || IsMaterialField(f) || added.Contains(f)) continue;
                    string ev;
                    if (row.Prop.Edited.TryGetValue(f, out ev)) {
                        added.Add(f);
                        list.Add(new KeyValuePair<string, string>(f, ev));
                        overwriteKeys.Add(f);
                    }
                }
            }

            // 3. 已编辑但列被移除的残留键照样落盘
            foreach (var pair in row.Prop.Edited) {
                if (added.Add(pair.Key)) {
                    list.Add(pair);
                    overwriteKeys.Add(pair.Key);
                }
            }

            // 3b. 八大类多别名镜像与记忆未同步落盘（防止文件同时存在 零件八大类 与 旧版 八大类类别 时重载反弹）
            if (row.IsCategoryEdited || (includeUnsyncedCore && IsCategoryUnsynced(row, hostPropCardFields))) {
                string catText = BomRules.HostPropCardCategoryName(row.Bom.Category);
                string[] catKeys = { "零件八大类", "八大类类别", "八大类" };
                for (int ci = 0; ci < catKeys.Length; ci++) {
                    string ck = catKeys[ci];
                    bool want = row.Prop.Original.ContainsKey(ck)
                        || (string.Equals(ck, "零件八大类", StringComparison.Ordinal) && hostPropCardFields != null && hostPropCardFields.Contains("零件八大类"));
                    if (want && added.Add(ck)) {
                        list.Add(new KeyValuePair<string, string>(ck, catText));
                        overwriteKeys.Add(ck);
                    }
                }
            }

            // 4. 标准 OLE 属性与模板孪生键双向同步（作者/Author ↔ 设计、版本号/Revision ↔ 版本号1）
            var authorSpec = PropCardStandardProps.Find("作者");
            string editedAuthor;
            if (row.Prop.TryGetEditedForSpec(authorSpec, out editedAuthor)
                && !row.Prop.IsEdited("设计")
                && !added.Contains("设计")
                && (row.Prop.Original.ContainsKey("设计") || ContainsExact(configuredFields, "设计") || (hostPropCardFields != null && hostPropCardFields.Contains("设计")))) {
                added.Add("设计");
                list.Add(new KeyValuePair<string, string>("设计", editedAuthor ?? ""));
                overwriteKeys.Add("设计");
            }
            string editedDesign;
            if (row.Prop.Edited.TryGetValue("设计", out editedDesign)
                && !row.Prop.IsEditedAnyAlias(authorSpec)
                && !HasAddedForSpec(added, authorSpec)
                && (row.Prop.Has("作者") || ContainsStandardField(configuredFields, "作者") || (hostPropCardFields != null && hostPropCardFields.Contains("作者")))) {
                added.Add("作者");
                list.Add(new KeyValuePair<string, string>("作者", editedDesign ?? ""));
                overwriteKeys.Add("作者");
            }
            var revSpec = PropCardStandardProps.Find("版本号");
            string editedRev;
            if (row.Prop.TryGetEditedForSpec(revSpec, out editedRev)
                && !row.Prop.IsEdited("版本号1")
                && !added.Contains("版本号1")
                && (row.Prop.Original.ContainsKey("版本号1") || ContainsExact(configuredFields, "版本号1") || (hostPropCardFields != null && hostPropCardFields.Contains("版本号1")))) {
                added.Add("版本号1");
                list.Add(new KeyValuePair<string, string>("版本号1", editedRev ?? ""));
                overwriteKeys.Add("版本号1");
            }
            string editedVer1;
            if (row.Prop.Edited.TryGetValue("版本号1", out editedVer1)
                && !row.Prop.IsEditedAnyAlias(revSpec)
                && !HasAddedForSpec(added, revSpec)
                && (row.Prop.Has("版本号") || ContainsStandardField(configuredFields, "版本号") || (hostPropCardFields != null && hostPropCardFields.Contains("版本号")))) {
                added.Add("版本号");
                list.Add(new KeyValuePair<string, string>("版本号", editedVer1 ?? ""));
                overwriteKeys.Add("版本号");
            }

            // 5. 未显式编辑但存在脱节的标准 OLE 属性与孪生属性（如旧版写入的 Custom["作者"]/["AUTHOR"] 尚未落盘到 SummaryInformation["作者"]，或 Custom["设计"] 为空/admin）
            if (includeUnsyncedCore) {
                var stdSyncs = CollectUnsyncedStandardOrSiblingWrites(row);
                for (int i = 0; i < stdSyncs.Count; i++) {
                    var pair = stdSyncs[i];
                    var pSpec = PropCardStandardProps.Find(pair.Key);
                    if (pSpec != null && HasAddedForSpec(added, pSpec)) continue;
                    if (added.Add(pair.Key)) {
                        list.Add(pair);
                        overwriteKeys.Add(pair.Key);
                    }
                }
            }

            // 6. 最后再补齐非核心、非标准扩展列里缺失的占位空键（不覆盖前面已生成的显式编辑与孪生镜像）
            if (fillMissing && configuredFields != null) {
                for (int i = 0; i < configuredFields.Count; i++) {
                    string f = (configuredFields[i] ?? "").Trim();
                    if (f.Length == 0 || IsCoreSharedField(f) || IsMaterialField(f) || added.Contains(f)) continue;
                    if (!row.Prop.Has(f) && !PropCardStandardProps.IsStandardField(f)) {
                        added.Add(f);
                        list.Add(new KeyValuePair<string, string>(f, ""));
                    }
                }
            }
            return list;
        }

        static bool HasAddedForSpec(HashSet<string> added, StandardPropSpec spec) {
            if (added == null || spec == null) return false;
            if (added.Contains(spec.CanonicalKey)) return true;
            for (int i = 0; i < spec.ComNames.Length; i++) {
                if (added.Contains(spec.ComNames[i])) return true;
            }
            return false;
        }

        static bool ContainsStandardField(IList<string> list, string canonicalKey) {
            if (list == null || string.IsNullOrEmpty(canonicalKey)) return false;
            var spec = PropCardStandardProps.Find(canonicalKey);
            if (spec == null) return ContainsExact(list, canonicalKey);
            for (int i = 0; i < list.Count; i++) {
                var itemSpec = PropCardStandardProps.Find(list[i]);
                if (itemSpec != null && string.Equals(itemSpec.CanonicalKey, spec.CanonicalKey, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static bool ContainsExact(IList<string> list, string target) {
            if (list == null || string.IsNullOrEmpty(target)) return false;
            for (int i = 0; i < list.Count; i++) {
                if (string.Equals(list[i], target, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        static bool AnyAliasConfigured(string canonicalField, IList<string> configuredFields) {
            if (configuredFields == null) return false;
            var group = CoreAliasGroup(canonicalField);
            for (int i = 0; i < group.Length; i++) {
                if (ContainsExact(configuredFields, group[i])) return true;
            }
            return false;
        }

        // 一键联动：用图号填入新文件名
        public static int SyncDrawingNoToNewName(IEnumerable<WorkbenchRow> targets) {
            int n = 0;
            foreach (var r in targets) {
                if (r.Rename.Locked.Length > 0) continue;
                string dno = (r.GetPropValue("图号") ?? "").Trim();
                if (dno.Length == 0) continue;
                r.Rename.SetNewBase(dno);
                n++;
            }
            return n;
        }

        // 一键联动：用当前文件名（优先用待改的新文件名）同步写入图号
        public static int SyncFileNameToDrawingNo(IEnumerable<WorkbenchRow> targets) {
            int n = 0;
            foreach (var r in targets) {
                if (r.IsDraftOnly) continue;
                string baseName = r.Rename.NewBase;
                if (string.IsNullOrWhiteSpace(baseName)) continue;
                r.SetPropValue("图号", baseName);
                n++;
            }
            return n;
        }

        // ---- 类 Excel 表格排序与列筛选纯逻辑 ----

        public const string BlankToken = "(空白)";

        // 取出行在指定列键（稳定键，不受自定义列增删影响）上的展示文本
        public static string CellTextByKey(WorkbenchRow r, string colKey, string statusText) {
            if (r == null || string.IsNullOrEmpty(colKey)) return "";
            if (colKey.StartsWith("prop:", StringComparison.Ordinal)) {
                return r.GetPropValue(colKey.Substring(5)) ?? "";
            }
            switch (colKey) {
                case "col:sel": return r.Bom.Selected ? "已勾选" : "未勾选";
                case "col:codereq": return r.Bom.Selected ? (r.Bom.IncludeInCodeRequest ? "申请编码" : "不申请") : "未选导出";
                case "col:kind": return r.Rename.Kind ?? "";
                case "col:old": return r.Rename.FileName ?? "";
                case "col:new": return r.Rename.NewBase ?? "";
                case "col:mat": return r.Bom.Material ?? "";
                case "col:cat": return BomRules.CategoryLabel(r.Bom.Category);
                case "col:change": return r.Bom.ChangeReason ?? "";
                case "col:remark": return r.Bom.Remark ?? "";
                case "col:code": return r.Bom.Code ?? "";
                case "col:ldno": return r.Bom.LookupDrawingNo ?? "";
                case "col:lname": return r.Bom.LookupPartName ?? "";
                case "col:draft": return r.DraftDisplay ?? "";
                case "col:status": return statusText ?? "";
                default: return "";
            }
        }

        public static string FilterToken(string raw) {
            string s = (raw ?? "").Trim();
            return s.Length == 0 ? BlankToken : s;
        }

        // 判断某行是否通过全部列筛选（可跳过 excludeColKey，用于生成该列筛选菜单的级联候选项）
        public static bool PassesColumnFilters(WorkbenchRow r, string statusText, IDictionary<string, HashSet<string>> activeFilters, string excludeColKey) {
            if (activeFilters == null || activeFilters.Count == 0) return true;
            foreach (var kv in activeFilters) {
                if (excludeColKey != null && string.Equals(kv.Key, excludeColKey, StringComparison.Ordinal)) continue;
                if (kv.Value == null) continue;
                string tok = FilterToken(CellTextByKey(r, kv.Key, statusText));
                if (!kv.Value.Contains(tok)) return false;
            }
            return true;
        }

        // 统计某列的所有唯一值及出现次数（自然排序，(空白) 放最前方便一键找空）
        public static List<KeyValuePair<string, int>> DistinctColumnValues(IEnumerable<WorkbenchRow> candidateRows, string colKey, Func<WorkbenchRow, string> statusOf) {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var r in candidateRows) {
                string tok = FilterToken(CellTextByKey(r, colKey, statusOf != null ? statusOf(r) : ""));
                int c;
                counts.TryGetValue(tok, out c);
                counts[tok] = c + 1;
            }
            var list = counts.ToList();
            list.Sort((a, b) => {
                if (a.Key == BlankToken && b.Key != BlankToken) return -1;
                if (b.Key == BlankToken && a.Key != BlankToken) return 1;
                return NaturalCompare(a.Key, b.Key);
            });
            return list;
        }

        // 工程自然排序：SK26.01-SD-15-2 排在 SK26.01-SD-15-10 前面，数字按数值比、其余不分大小写
        public static int NaturalCompare(string a, string b) {
            a = a ?? "";
            b = b ?? "";
            int ia = 0, ib = 0, na = a.Length, nb = b.Length;
            while (ia < na && ib < nb) {
                char ca = a[ia], cb = b[ib];
                if (ca >= '0' && ca <= '9' && cb >= '0' && cb <= '9') {
                    int sa = ia; while (ia < na && a[ia] >= '0' && a[ia] <= '9') ia++;
                    int sb = ib; while (ib < nb && b[ib] >= '0' && b[ib] <= '9') ib++;
                    // 去前导零比较数值大小
                    int za = sa; while (za < ia - 1 && a[za] == '0') za++;
                    int zb = sb; while (zb < ib - 1 && b[zb] == '0') zb++;
                    int la = ia - za, lb = ib - zb;
                    if (la != lb) return la.CompareTo(lb);
                    for (int k = 0; k < la; k++) {
                        if (a[za + k] != b[zb + k]) return a[za + k].CompareTo(b[zb + k]);
                    }
                    // 数值相同则短的在前（如 "2" vs "02"）
                    if ((ia - sa) != (ib - sb)) return (ia - sa).CompareTo(ib - sb);
                } else {
                    int cmp = StringComparer.OrdinalIgnoreCase.Compare(ca.ToString(), cb.ToString());
                    if (cmp != 0) return cmp;
                    ia++; ib++;
                }
            }
            return (na - ia).CompareTo(nb - ib);
        }

        // 对可见行排序（sortDir: 1 升序，-1 降序，0 保持默认；文本空白项始终置底，与 Excel/WPS 一致）
        public static void SortRows(List<WorkbenchRow> list, string colKey, int sortDir, Func<WorkbenchRow, string> statusOf) {
            if (list == null || list.Count <= 1 || sortDir == 0 || string.IsNullOrEmpty(colKey)) return;
            // 稳定排序：带原始下标兜底，相等元素不抖动
            var indexed = new List<KeyValuePair<int, WorkbenchRow>>(list.Count);
            for (int i = 0; i < list.Count; i++) indexed.Add(new KeyValuePair<int, WorkbenchRow>(i, list[i]));
            indexed.Sort((x, y) => {
                int c = CompareRowsByColumn(x.Value, y.Value, colKey, sortDir, statusOf);
                if (c != 0) return c;
                return x.Key.CompareTo(y.Key);
            });
            list.Clear();
            for (int i = 0; i < indexed.Count; i++) list.Add(indexed[i].Value);
        }

        static int CompareRowsByColumn(WorkbenchRow a, WorkbenchRow b, string colKey, int sortDir, Func<WorkbenchRow, string> statusOf) {
            if (colKey == "col:sel") {
                // 升序：已勾选排前面；降序：未勾选排前面
                int c = b.Bom.Selected.CompareTo(a.Bom.Selected);
                return sortDir > 0 ? c : -c;
            }
            if (colKey == "col:codereq") {
                int ra = a.Bom.Selected ? (a.Bom.IncludeInCodeRequest ? 2 : 1) : 0;
                int rb = b.Bom.Selected ? (b.Bom.IncludeInCodeRequest ? 2 : 1) : 0;
                int c = rb.CompareTo(ra);
                return sortDir > 0 ? c : -c;
            }
            if (colKey == "prop:数量") {
                bool qtyEmptyA = a.Bom.QuantityBlank || a.Bom.Quantity <= 0;
                bool qtyEmptyB = b.Bom.QuantityBlank || b.Bom.Quantity <= 0;
                if (qtyEmptyA && qtyEmptyB) return 0;
                if (qtyEmptyA) return 1;
                if (qtyEmptyB) return -1;
                int c = a.Bom.Quantity.CompareTo(b.Bom.Quantity);
                return sortDir > 0 ? c : -c;
            }
            if (colKey == "col:cat") {
                int c = a.Bom.Category.CompareTo(b.Bom.Category);
                return sortDir > 0 ? c : -c;
            }
            string sa = CellTextByKey(a, colKey, statusOf != null ? statusOf(a) : "");
            string sb = CellTextByKey(b, colKey, statusOf != null ? statusOf(b) : "");
            // 空白值无论升序还是降序都固定排在底部（Excel / WPS 标准习惯）
            bool ea = string.IsNullOrWhiteSpace(sa), eb = string.IsNullOrWhiteSpace(sb);
            if (ea && eb) return 0;
            if (ea) return 1;
            if (eb) return -1;
            int cmp = NaturalCompare(sa, sb);
            return sortDir > 0 ? cmp : -cmp;
        }

        // 把选中格子格式化为干净的 Excel / WPS 制表符文本（过滤换行符/制表符，避免粘贴错列）
        public static string FormatClipboardBlock(IList<IList<string>> rows) {
            if (rows == null || rows.Count == 0) return "";
            var sb = new System.Text.StringBuilder();
            for (int r = 0; r < rows.Count; r++) {
                if (r > 0) sb.Append("\r\n");
                var cols = rows[r];
                if (cols == null) continue;
                for (int c = 0; c < cols.Count; c++) {
                    if (c > 0) sb.Append('\t');
                    string v = cols[c] ?? "";
                    if (v.IndexOfAny(new[] { '\r', '\n', '\t' }) >= 0) {
                        v = v.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
                    }
                    sb.Append(v);
                }
            }
            return sb.ToString();
        }
    }
}
